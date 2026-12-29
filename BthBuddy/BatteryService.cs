using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace BthBuddy
{
    /// <summary>
    /// 读设备电量。走标准 GATT 电池服务：
    ///
    ///   服务 0000180F-0000-1000-8000-00805F9B34FB  (Battery Service)
    ///   特征 00002A19-0000-1000-8000-00805F9B34FB  (Battery Level，值就是 0~100 的单字节)
    ///
    /// 两条硬规矩：
    ///
    /// 1) **只读已经连着的设备**。读 GATT 本身要建立连接，对一台没连着的设备主动去连，
    ///    等于替用户做决定 —— 会耗电、会唤醒设备、耳机还可能有一声提示音。所以不连不读。
    /// 2) **只读有 BLE 通道的设备**。经典蓝牙（A2DP 耳机、HID 键鼠）根本没有 GATT 服务，
    ///    去读只会白等一次超时。
    ///
    /// 读一次要 0.5~2 秒，所以整个过程异步跑，卡片先出来，读到再把数字亮上去。
    /// </summary>
    internal static class BatteryService
    {
        /// <summary>电量不会秒变，缓存两分钟足够，避免每次弹窗都去读一遍。</summary>
        private const int CacheSeconds = 120;

        /// <summary>读不到也算一种结论，缓存久一点（5 分钟），不然每次弹窗都要白等一次超时。</summary>
        private const int NoBatteryCacheSeconds = 300;

        private sealed class CacheEntry
        {
            public int Level;        // -1 表示读不到
            public DateTime At;
        }

        private static readonly Dictionary<ulong, CacheEntry> Cache = new Dictionary<ulong, CacheEntry>();
        private static readonly object Gate = new object();

        /// <summary>
        /// 异步取电量。cacheHit 时直接回调；否则后台读，读到再回调。
        /// apply 可能在工作线程被调用，UI 相关的封送由调用方负责。
        /// 读不到就永远不回调 —— 卡片上不出现电量即可，不需要"电量未知"这种噪音。
        /// </summary>
        internal static void Begin(BthDevice device, Action<int> apply)
        {
            if (device == null || apply == null) return;
            if (!device.Connected || !device.IsLe) return;

            ulong address = device.Address;

            int cached;
            if (TryGetCache(address, out cached))
            {
                if (cached >= 0) apply(cached);
                return;
            }

            Task.Run(() =>
            {
                int level;
                bool ok = TryRead(address, out level);

                lock (Gate)
                {
                    Cache[address] = new CacheEntry
                    {
                        Level = ok ? level : -1,
                        At = DateTime.UtcNow,
                    };
                }

                if (ok) apply(level);
            });
        }

        private static bool TryGetCache(ulong address, out int level)
        {
            lock (Gate)
            {
                CacheEntry e;
                if (!Cache.TryGetValue(address, out e))
                {
                    level = -1;
                    return false;
                }

                int ttl = e.Level >= 0 ? CacheSeconds : NoBatteryCacheSeconds;
                if ((DateTime.UtcNow - e.At).TotalSeconds > ttl)
                {
                    Cache.Remove(address);
                    level = -1;
                    return false;
                }

                level = e.Level;
                return true;
            }
        }

        private static bool TryRead(ulong address, out int level)
        {
            level = -1;
            BluetoothLEDevice dev = null;

            try
            {
                dev = WinBt.Await(BluetoothLEDevice.FromBluetoothAddressAsync(address));
                if (dev == null) return false;

                GattDeviceServicesResult services = WinBt.Await(dev.GetGattServicesForUuidAsync(GattServiceUuids.Battery));
                if (services.Status != GattCommunicationStatus.Success
                    || services.Services == null || services.Services.Count == 0)
                    return false;

                GattCharacteristicsResult chars = WinBt.Await(
                    services.Services[0].GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel));
                if (chars.Status != GattCommunicationStatus.Success
                    || chars.Characteristics == null || chars.Characteristics.Count == 0)
                    return false;

                // Uncached：系统会缓存 GATT 读值，读缓存等于永远看到第一次的结果
                GattReadResult read = WinBt.Await(
                    chars.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached));
                if (read.Status != GattCommunicationStatus.Success || read.Value == null || read.Value.Length == 0)
                    return false;

                var reader = Windows.Storage.Streams.DataReader.FromBuffer(read.Value);
                byte raw = reader.ReadByte();

                // 规范里就是 0~100 的百分比，超出范围说明这台设备拿这特征干别的去了
                if (raw > 100) return false;

                level = raw;
                return true;
            }
            catch (Exception ex)
            {
                // 设备中途被拿走、配对失效、服务被占用都会抛，都当作"读不到"处理
                Program.LogError(ex);
                return false;
            }
            finally
            {
                if (dev != null)
                {
                    try { dev.Dispose(); }
                    catch { }
                }
            }
        }
    }
}
