using System;
using System.Collections.Generic;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace BthBuddy
{
    /// <summary>
    /// 状态变化监听。轮询有个死穴：如果把"断开→重连"在两次扫描之间做完，
    /// 轮询看到的前后两次都是"已连接"，变化就被吃掉了。所以用 DeviceWatcher
    /// 订阅系统事件，连上的瞬间就能拿到通知。
    ///
    /// 这里挂两套 watcher，互为保险：
    ///
    ///   A) 全量选择器 + 盯 Updated 里的 IsConnected 属性。
    ///      Updated 事件的 Properties 只带"变化了的属性"，所以能拿到 IsConnected
    ///      就说明连接状态真的变了；拿不到就整个丢掉（绝不能当 false）。
    ///      缺点是 AEP 上的 Updated 本身不太可靠，偶尔不来。
    ///
    ///   B) GetDeviceSelectorFromConnectionStatus(Connected) —— 选择器里就写死了
    ///      "只要已连接的设备"。设备一断开就离开结果集 → Removed，
    ///      一重连就进入结果集 → Added。把"状态变化"变成"出现/消失"，
    ///      这是 Windows 官方给连接状态通知准备的用法，比盯属性稳。
    ///
    /// 两套同时命中也没关系，上层 AppHost 按地址做了 10 秒防抖。
    /// </summary>
    internal static class WinBtWatcher
    {
        internal sealed class StateChange
        {
            public ulong Address;
            public bool Connected;
            public string Name;
            public string Category;
            public bool IsLe;
            /// <summary>true = 来自"只匹配已连接"的 watcher（命中 Added / Removed 边界）。</summary>
            public bool FromConnSelector;
        }

        /// <summary>可能在任意线程回调。</summary>
        public static event Action<StateChange> Changed;

        /// <summary>
        /// 诊断用：按"只匹配已连接"的选择器直接查一遍，看它到底圈中了哪几台。
        /// 选择器要是写错了，事件永远不会来 —— 先确认这个集合对不对。
        /// </summary>
        internal static List<string> ProbeConnectedSelector()
        {
            var lines = new List<string>();

            string selClassic = BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            string selLe = BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);

            lines.Add("经典 AQS: " + selClassic);
            lines.Add("LE   AQS: " + selLe);
            lines.Add("");

            ProbeOne(lines, selClassic, "经典", DeviceInformationKind.AssociationEndpoint);
            ProbeOne(lines, selClassic, "经典", DeviceInformationKind.Device);
            ProbeOne(lines, selLe, "LE", DeviceInformationKind.AssociationEndpoint);
            ProbeOne(lines, selLe, "LE", DeviceInformationKind.Device);

            // 对照：全量 AEP 里 IsConnected=true 的到底是谁
            lines.Add("");
            lines.Add("对照（全量 AEP 里 IsConnected=true 的设备）:");
            ProbeConnectedProperty(lines, false);
            ProbeConnectedProperty(lines, true);

            return lines;
        }

        private static void ProbeConnectedProperty(List<string> lines, bool isLe)
        {
            try
            {
                string sel = isLe ? BluetoothLEDevice.GetDeviceSelector() : BluetoothDevice.GetDeviceSelector();
                IReadOnlyList<DeviceInformation> list = WinBt.Await(
                    DeviceInformation.FindAllAsync(sel, Props, DeviceInformationKind.AssociationEndpoint));

                int n = 0;
                foreach (DeviceInformation di in list)
                {
                    object v;
                    if (!di.Properties.TryGetValue("System.Devices.Aep.IsConnected", out v) || !(v is bool) || !(bool)v) continue;
                    n++;
                    lines.Add("    [" + (isLe ? "LE" : "经典") + "] " + (di.Name ?? "(无名)") + "  "
                              + string.Format("{0:X12}", WinBt.ParseAddress(di.Id)));
                }
                lines.Add("  共 " + n + " 台（" + (isLe ? "LE" : "经典") + " 全量 " + list.Count + " 台）");
            }
            catch (Exception ex)
            {
                lines.Add("  失败: " + ex.Message);
            }
        }

        private static void ProbeOne(List<string> lines, string selector, string tag, DeviceInformationKind kind)
        {
            try
            {
                IReadOnlyList<DeviceInformation> list = WinBt.Await(
                    DeviceInformation.FindAllAsync(selector, Props, kind));

                lines.Add(tag + " + " + kind + " → " + list.Count + " 台");
                foreach (DeviceInformation di in list)
                    lines.Add("    " + (di.Name ?? "(无名)") + "  " + string.Format("{0:X12}", WinBt.ParseAddress(di.Id)));
            }
            catch (Exception ex)
            {
                lines.Add(tag + " + " + kind + " 失败: " + ex.Message);
                Program.LogError(ex);
            }
        }

        private static readonly string[] Props = { "System.Devices.Aep.IsConnected", "System.Devices.Aep.Category" };

        /// <summary>一个 watcher 连同它的上下文。</summary>
        private sealed class Slot
        {
            public DeviceWatcher Watcher;
            public bool IsLe;
            /// <summary>true = 选择器只匹配"已连接"的设备，Added 即代表刚连上。</summary>
            public bool ConnOnly;
            public DateTime StartedAt;
            public volatile bool Primed;
        }

        private static readonly List<Slot> _slots = new List<Slot>();

        public static void Start()
        {
            Stop();

            // A: 全量（含未连接的），靠 Updated 里的 IsConnected 判断
            AddSafe(BluetoothDevice.GetDeviceSelector, false, false);
            AddSafe(BluetoothLEDevice.GetDeviceSelector, true, false);

            // B: 只订阅"已连接"，靠 Added / Removed 判断连接与断开
            AddSafe(() => BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), false, true);
            AddSafe(() => BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), true, true);
        }

        public static void Stop()
        {
            Slot[] pending;
            lock (_slots)
            {
                pending = _slots.ToArray();
                _slots.Clear();
            }
            foreach (Slot s in pending)
            {
                DeviceWatcher w = s.Watcher;
                if (w == null) continue;
                try
                {
                    if (w.Status == DeviceWatcherStatus.Started || w.Status == DeviceWatcherStatus.EnumerationCompleted)
                        w.Stop();
                    w.Added -= OnAdded;
                    w.Updated -= OnUpdated;
                    w.Removed -= OnRemoved;
                    w.EnumerationCompleted -= OnEnumDone;
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// 单个 watcher 建失败不影响其它的 —— 老系统上某个选择器不支持是常事。
        /// </summary>
        private static void AddSafe(Func<string> selectorFactory, bool isLe, bool connOnly)
        {
            try
            {
                var slot = new Slot
                {
                    IsLe = isLe,
                    ConnOnly = connOnly,
                    StartedAt = DateTime.UtcNow,
                };

                slot.Watcher = DeviceInformation.CreateWatcher(
                    selectorFactory(), Props, DeviceInformationKind.AssociationEndpoint);

                slot.Watcher.Added += OnAdded;
                slot.Watcher.Updated += OnUpdated;
                slot.Watcher.Removed += OnRemoved;
                slot.Watcher.EnumerationCompleted += OnEnumDone;

                lock (_slots) _slots.Add(slot);
                slot.Watcher.Start();
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        private static Slot Find(DeviceWatcher w)
        {
            if (w == null) return null;
            lock (_slots) return _slots.Find(slot => ReferenceEquals(slot.Watcher, w));
        }

        /// <summary>
        /// 启动瞬间会先来一大串 Added（当前已在范围内的设备），那些不是"刚连上"，
        /// 不能弹窗。用 EnumerationCompleted 把首屏枚举排除掉；
        /// 另加 3 秒兜底，防止某些系统上事件没来把我们永久卡在未就绪状态。
        /// </summary>
        private static bool IsLive(Slot s)
        {
            if (s.Primed) return true;
            if ((DateTime.UtcNow - s.StartedAt).TotalSeconds > 3)
            {
                s.Primed = true;
                return true;
            }
            return false;
        }

        private static void OnEnumDone(DeviceWatcher sender, object args)
        {
            Slot s = Find(sender);
            if (s != null) s.Primed = true;
        }

        private static void OnAdded(DeviceWatcher sender, DeviceInformation di)
        {
            Slot s = Find(sender);
            if (s == null || !IsLive(s)) return;
            Publish(di.Id, di.Name, di.Properties, s.IsLe, false, s.ConnOnly);
        }

        private static void OnUpdated(DeviceWatcher sender, DeviceInformationUpdate du)
        {
            Slot s = Find(sender);
            if (s == null || !IsLive(s)) return;
            Publish(du.Id, null, du.Properties, s.IsLe, true, false);
        }

        private static void OnRemoved(DeviceWatcher sender, DeviceInformationUpdate du)
        {
            Slot s = Find(sender);
            if (s == null || !IsLive(s)) return;
            if (!s.ConnOnly) return;   // 全量 watcher 的 Removed 是"忘了这台设备"，不是断连

            ulong addr = WinBt.ParseAddress(du.Id);
            if (addr == 0) return;

            Raise(new StateChange { Address = addr, Connected = false, IsLe = s.IsLe });
        }

        /// <param name="fromUpdate">
        /// 更新事件里的 Properties 只带"变化了的那几个属性"。如果这次更新与连接状态无关，
        /// 就取不到 IsConnected —— 这时必须整个丢掉，绝不能当成 connected=false 上报。
        /// </param>
        /// <param name="connOnly">
        /// 来自"只匹配已连接"的 watcher。选择器本身就是状态判据，Added 即等于已连接，
        /// 不用再等 IsConnected 属性（有些设备这一项干脆不出现）。
        /// </param>
        private static void Publish(string id, string name, IReadOnlyDictionary<string, object> props,
                                    bool isLe, bool fromUpdate, bool connOnly)
        {
            try
            {
                ulong addr = WinBt.ParseAddress(id);
                if (addr == 0) return;

                var ch = new StateChange { Address = addr, Name = name, IsLe = isLe, FromConnSelector = connOnly };

                object v = null;
                bool hasConn = props != null
                               && props.TryGetValue("System.Devices.Aep.IsConnected", out v)
                               && v is bool;

                if (fromUpdate && !hasConn) return;   // 与连接无关的更新，忽略

                ch.Connected = connOnly || (hasConn && (bool)v);

                if (props != null && props.TryGetValue("System.Devices.Aep.Category", out v) && v != null)
                {
                    var arr = v as string[];
                    ch.Category = arr != null ? (arr.Length > 0 ? arr[0] : null) : v as string;
                }

                Raise(ch);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        private static void Raise(StateChange ch)
        {
            Action<StateChange> h = Changed;
            if (h == null) return;
            try
            {
                h(ch);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }
    }

    /// <summary>
    /// WinRT 通道。为什么需要它：
    ///
    /// 1) Win32 的 BluetoothAPIs 只枚举经典蓝牙（BR/EDR）。现在绝大多数鼠标、键盘、
    ///    部分耳机走 BLE，在那边**一台都看不到**，所以会漏设备。
    /// 2) 经典设备的 fConnected 常常滞后，实测连着耳机也报未连接。
    ///
    /// 这里用一次 AssociationEndpoint 查询，同时拿到：全部设备 + 是否连接 + 设备类别。
    /// 关键点：只查 DeviceInformation 的属性，不去 BluetoothDevice.FromIdAsync 建设备对象，
    /// 因此不会触发任何连接动作，纯读。
    /// </summary>
    internal static class WinBt
    {
        private const string KeyConnected = "System.Devices.Aep.IsConnected";
        private const string KeyCategory = "System.Devices.Aep.Category";

        internal sealed class Entry
        {
            public ulong Address;
            public string Name;
            public bool Connected;
            public bool HasConnectionState;
            public string Category;
            public bool IsLe;
        }

        internal sealed class Snapshot
        {
            public readonly List<Entry> Items = new List<Entry>();
            public string Error;
        }

        public static Snapshot Query()
        {
            var snap = new Snapshot();
            var seen = new Dictionary<ulong, int>();

            try
            {
                Collect(snap, seen, BluetoothDevice.GetDeviceSelector(), false);
            }
            catch (Exception ex)
            {
                snap.Error = ex.Message;
                Program.LogError(ex);
            }

            try
            {
                Collect(snap, seen, BluetoothLEDevice.GetDeviceSelector(), true);
            }
            catch (Exception ex)
            {
                if (snap.Error == null) snap.Error = ex.Message;
                Program.LogError(ex);
            }

            return snap;
        }

        private static void Collect(Snapshot snap, Dictionary<ulong, int> seen, string selector, bool isLe)
        {
            var props = new[] { KeyConnected, KeyCategory };

            IReadOnlyList<DeviceInformation> list = Await(
                DeviceInformation.FindAllAsync(selector, props, DeviceInformationKind.AssociationEndpoint));

            foreach (DeviceInformation di in list)
            {
                ulong addr = ParseAddress(di.Id);
                if (addr == 0) continue;

                var e = new Entry { Address = addr, Name = di.Name, IsLe = isLe };

                object v;
                if (di.Properties.TryGetValue(KeyConnected, out v) && v is bool value)
                {
                    e.Connected = value;
                    e.HasConnectionState = true;
                }

                if (di.Properties.TryGetValue(KeyCategory, out v) && v != null)
                {
                    // 这个属性是 string[]，取第一项即可
                    var arr = v as string[];
                    e.Category = arr != null
                        ? (arr.Length > 0 ? arr[0] : null)
                        : v as string;
                }

                int idx;
                if (seen.TryGetValue(addr, out idx))
                {
                    // 双模设备两边都会冒出来：保留连接状态更可信的那条，类别优先用非 Unknown 的
                    Entry old = snap.Items[idx];
                    old.Connected |= e.Connected;
                    old.HasConnectionState |= e.HasConnectionState;
                    // IsLe 也要取或：经典那一遍先跑，会把双模设备标成"非 LE"，
                    // 后面读电量就以为它没有 BLE 通道而直接跳过了。
                    old.IsLe |= e.IsLe;
                    if (string.IsNullOrEmpty(old.Category) || old.Category == "Unknown") old.Category = e.Category;
                    if (string.IsNullOrWhiteSpace(old.Name)) old.Name = e.Name;
                }
                else
                {
                    seen[addr] = snap.Items.Count;
                    snap.Items.Add(e);
                }
            }
        }

        /// <summary>从 AEP Id 里抠出对端 MAC。经典形如 Bluetooth#Bluetoothaa-bb-...，BLE 形如 BluetoothLE#BluetoothLEaa-bb-...</summary>
        internal static ulong ParseAddress(string id)
        {
            if (string.IsNullOrEmpty(id)) return 0;

            int dash = id.LastIndexOf('-');
            if (dash < 0 || dash + 1 >= id.Length) return 0;

            string mac = id.Substring(dash + 1).Replace('-', ':');
            string[] parts = mac.Split(':');
            if (parts.Length != 6) return 0;

            ulong value = 0;
            foreach (string p in parts)
            {
                byte b;
                if (!byte.TryParse(p, System.Globalization.NumberStyles.HexNumber, null, out b)) return 0;
                value = (value << 8) | b;
            }
            return value;
        }

        /// <summary>
        /// 不用 System.Runtime.WindowsRuntime 的 AsTask（它在本机不是标准引用），
        /// 直接轮询 IAsyncOperation.Status + GetResults 同步等待。调用方都是后台线程。
        /// </summary>
        internal static T Await<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (op.Status == Windows.Foundation.AsyncStatus.Started && DateTime.UtcNow < deadline)
                System.Threading.Thread.Sleep(8);

            if (op.Status != Windows.Foundation.AsyncStatus.Completed)
                throw new Exception("WinRT 查询未完成，Status = " + op.Status + "，ErrorCode = " + op.ErrorCode);

            return op.GetResults();
        }
    }
}
