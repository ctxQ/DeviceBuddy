using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace BthBuddy
{
    internal enum DeviceKind
    {
        Unknown,
        Computer,
        Phone,
        Headphones,
        Speaker,
        Mouse,
        Keyboard,
        Wearable,
        Audio,
    }

    internal sealed class BthDevice
    {
        public string Name;
        public ulong Address;
        public uint ClassOfDevice;
        public bool Connected;
        public bool Remembered;
        public bool Authenticated;
        public DeviceKind Kind;
        public string KindText;

        /// <summary>是否是 BLE（低功耗蓝牙）设备。这类设备 Win32 的经典蓝牙 API 看不到。</summary>
        public bool IsLe;

        public string AddressText
        {
            get
            {
                return string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}",
                    (Address >> 40) & 0xFF, (Address >> 32) & 0xFF, (Address >> 24) & 0xFF,
                    (Address >> 16) & 0xFF, (Address >> 8) & 0xFF, Address & 0xFF);
            }
        }

        public string Key { get { return Address.ToString("X12"); } }

        public string DisplayName
        {
            get { return string.IsNullOrWhiteSpace(Name) ? "未命名设备" : Name.Trim(); }
        }
    }

    /// <summary>
    /// 直接调用 Windows 的 BluetoothAPIs.dll。
    /// 不依赖任何第三方库，也不需要 .NET 运行时之外的组件。
    /// </summary>
    internal static class BluetoothApi
    {
        private const int ERROR_SUCCESS = 0;
        private const int ERROR_NO_MORE_ITEMS = 259;

        #region 结构体

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_FIND_RADIO_PARAMS
        {
            public uint dwSize;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_RADIO_INFO
        {
            public uint dwSize;
            public ulong bluetoothAddress;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
            public uint ulClassofDevice;
            public ushort lmpSubversion;
            public ushort manufacturer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort wYear;
            public ushort wMonth;
            public ushort wDayOfWeek;
            public ushort wDay;
            public ushort wHour;
            public ushort wMinute;
            public ushort wSecond;
            public ushort wMilliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_INFO
        {
            public uint dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            public int fConnected;
            public int fRemembered;
            public int fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public uint dwSize;
            public int fReturnAuthenticated;
            public int fReturnRemembered;
            public int fReturnUnknown;
            public int fReturnConnected;
            public int fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        private enum AUTHENTICATION_REQUIREMENTS : uint
        {
            BLUETOOTH_AUTHENTICATION_REQUIREMENTS_PROTECTION = 0x00000001,
            BLUETOOTH_AUTHENTICATION_REQUIREMENTS_PROTECTION_MITM = 0x00000002,
        }

        #endregion

        #region P/Invoke

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr hRadio);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern bool BluetoothFindRadioClose(IntPtr hFind);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern int BluetoothGetRadioInfo(IntPtr hRadio, ref BLUETOOTH_RADIO_INFO pRadioInfo);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS p, ref BLUETOOTH_DEVICE_INFO pDeviceInfo);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pDeviceInfo);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern int BluetoothGetDeviceInfo(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pDeviceInfo);

        // 注意：这个函数导出在 bthprops.cpl，不在 BluetoothAPIs.dll。
        // 写在 BluetoothAPIs.dll 里会 EntryPointNotFoundException（已在真实点按中踩到）。
        [DllImport("bthprops.cpl", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint BluetoothAuthenticateDeviceEx(
            IntPtr hwndParentIn,
            IntPtr hRadioIn,
            ref BLUETOOTH_DEVICE_INFO pbtdiInout,
            IntPtr pbtOobData,
            AUTHENTICATION_REQUIREMENTS authenticationRequirement);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        #endregion

        /// <summary>读取本机蓝牙适配器名称；没有适配器时返回 null。</summary>
        public static string GetRadioName()
        {
            IntPtr hRadio;
            IntPtr hFind = FindFirstRadio(out hRadio);
            if (hFind == IntPtr.Zero) return null;

            try
            {
                var info = new BLUETOOTH_RADIO_INFO();
                info.dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_RADIO_INFO));
                if (BluetoothGetRadioInfo(hRadio, ref info) == ERROR_SUCCESS && !string.IsNullOrWhiteSpace(info.szName))
                    return info.szName;
                return "蓝牙适配器";
            }
            finally
            {
                BluetoothFindRadioClose(hFind);
                CloseHandle(hRadio);
            }
        }

        private static IntPtr FindFirstRadio(out IntPtr hRadio)
        {
            var p = new BLUETOOTH_FIND_RADIO_PARAMS();
            p.dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_FIND_RADIO_PARAMS));
            return BluetoothFindFirstRadio(ref p, out hRadio);
        }

        /// <summary>
        /// 枚举设备。inquiry=true 时会真正发起蓝牙搜索，阻塞数秒（期间能发现附近未配对的设备）。
        /// </summary>
        public static List<BthDevice> Enumerate(bool inquiry, int timeoutMultiplier, out string error)
            => Enumerate(inquiry, timeoutMultiplier, out error, out _);

        internal static List<BthDevice> Enumerate(bool inquiry, int timeoutMultiplier, out string error,
                                                  out int nativeError)
        {
            error = null;
            nativeError = 0;
            var list = new List<BthDevice>();

            IntPtr hRadio;
            IntPtr hFindRadio = FindFirstRadio(out hRadio);
            if (hFindRadio == IntPtr.Zero)
            {
                // 经典适配器关闭或暂不可用时，Windows 仍可能提供已配对设备记录。
                MergeWinRt(list);
                error = list.Count == 0 ? "未找到蓝牙适配器" : "经典蓝牙不可用，当前显示系统中的蓝牙设备。";
                return list;
            }

            try
            {
                var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS();
                sp.dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_SEARCH_PARAMS));
                sp.fReturnAuthenticated = 1;
                sp.fReturnRemembered = 1;
                sp.fReturnConnected = 1;
                sp.fReturnUnknown = inquiry ? 1 : 0;
                sp.fIssueInquiry = inquiry ? 1 : 0;
                sp.cTimeoutMultiplier = (byte)timeoutMultiplier;
                sp.hRadio = hRadio;

                var info = NewDeviceInfo();
                IntPtr hFind = BluetoothFindFirstDevice(ref sp, ref info);

                if (hFind != IntPtr.Zero)
                {
                    try
                    {
                        do
                        {
                            list.Add(ToDevice(info));
                            info = NewDeviceInfo();
                        }
                        while (BluetoothFindNextDevice(hFind, ref info));
                    }
                    finally
                    {
                        BluetoothFindDeviceClose(hFind);
                    }
                }
                else
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_NO_MORE_ITEMS)
                    {
                        nativeError = err;
                        error = "枚举失败，错误码 " + err;
                    }
                }

                // 枚举返回的连接状态可能是快照，逐个刷新一次
                foreach (BthDevice d in list) Refresh(d, hRadio);
            }
            finally
            {
                BluetoothFindRadioClose(hFindRadio);
                CloseHandle(hRadio);
            }

            // 用 WinRT 补齐：修正连接状态 + 把 BLE 设备加进来
            MergeWinRt(list);

            return list;
        }

        /// <summary>
        /// 把 WinRT 查询结果并进 Win32 列表。
        /// Win32 那份负责 CoD 类型和经典设备的存在性，WinRT 这份负责真实的连接状态和 BLE 设备。
        /// </summary>
        private static void MergeWinRt(List<BthDevice> list)
        {
            WinBt.Snapshot snap = WinBt.Query();
            if (snap == null || snap.Items.Count == 0) return;

            var byAddr = new Dictionary<ulong, BthDevice>();
            foreach (BthDevice d in list) byAddr[d.Address] = d;

            foreach (WinBt.Entry e in snap.Items)
            {
                BthDevice d;
                if (byAddr.TryGetValue(e.Address, out d))
                {
                    // 属性缺失时保留经典通道读到的实际状态。
                    if (e.HasConnectionState) d.Connected = e.Connected;
                    // 同一个 MAC 既能进经典表也能进 BLE 表，只要有一边是 LE 就说明它有 BLE 通道
                    d.IsLe |= e.IsLe;
                    if (!string.IsNullOrWhiteSpace(e.Name)) d.Name = e.Name;
                    ApplyCategory(d, e.Category);
                }
                else
                {
                    var nd = new BthDevice
                    {
                        Address = e.Address,
                        Name = e.Name,
                        Connected = e.Connected,
                        Remembered = true,
                        Authenticated = true,
                        IsLe = e.IsLe,
                        Kind = DeviceKind.Unknown,
                        KindText = "蓝牙设备",
                    };
                    ApplyCategory(nd, e.Category);
                    list.Add(nd);
                    byAddr[nd.Address] = nd;
                }
            }
        }

        /// <summary>
        /// System.Devices.Aep.Category 给的类型比 CoD 更细（Input.Mouse / Audio.Headphone …），
        /// 有值就以它为准，没有就保留原来的 CoD 判定。
        /// </summary>
        internal static void ApplyCategory(BthDevice d, string category)
        {
            if (string.IsNullOrEmpty(category) || category == "Unknown")
            {
                GuessByName(d);
                return;
            }

            string c = category.ToLowerInvariant();

            if (c.StartsWith("input.mouse")) { d.Kind = DeviceKind.Mouse; d.KindText = "鼠标"; return; }
            if (c.StartsWith("input.keyboard")) { d.Kind = DeviceKind.Keyboard; d.KindText = "键盘"; return; }
            if (c.StartsWith("input.")) { d.Kind = DeviceKind.Keyboard; d.KindText = "输入设备"; return; }

            if (c.StartsWith("audio.headphone") || c.StartsWith("audio.headset")) { d.Kind = DeviceKind.Headphones; d.KindText = "耳机"; return; }
            if (c.StartsWith("audio.speaker") || c.StartsWith("audio.")) { d.Kind = DeviceKind.Speaker; d.KindText = "音箱"; return; }

            if (c.StartsWith("communication.headset")) { d.Kind = DeviceKind.Headphones; d.KindText = "通话耳机"; return; }

            if (c.StartsWith("computer")) { d.Kind = DeviceKind.Computer; d.KindText = "电脑"; return; }
            if (c.StartsWith("phone")) { d.Kind = DeviceKind.Phone; d.KindText = "手机"; return; }
            if (c.StartsWith("wearable")) { d.Kind = DeviceKind.Wearable; d.KindText = "穿戴设备"; return; }

            GuessByName(d);
        }

        /// <summary>Category 拿不到时按设备名兜底（BLE 设备的 Category 经常是 Unknown）。</summary>
        private static void GuessByName(BthDevice d)
        {
            if (d.Kind != DeviceKind.Unknown && !string.IsNullOrEmpty(d.KindText) && d.KindText != "蓝牙设备") return;

            string n = (d.Name ?? "").ToLowerInvariant();
            if (n.Length == 0) return;

            if (n.Contains("mouse") || n.Contains("鼠标")) { d.Kind = DeviceKind.Mouse; d.KindText = "鼠标"; return; }
            if (n.Contains("keyboard") || n.Contains("键盘")) { d.Kind = DeviceKind.Keyboard; d.KindText = "键盘"; return; }
            if (n.Contains("pad") || n.Contains("tab") || n.Contains("平板")) { d.Kind = DeviceKind.Computer; d.KindText = "平板"; return; }
            if (n.Contains("book") || n.Contains("laptop") || n.Contains("pc")) { d.Kind = DeviceKind.Computer; d.KindText = "电脑"; return; }
            if (n.Contains("phone") || n.Contains("手机")) { d.Kind = DeviceKind.Phone; d.KindText = "手机"; return; }
            if (n.Contains("watch") || n.Contains("band") || n.Contains("手环")) { d.Kind = DeviceKind.Wearable; d.KindText = "穿戴设备"; return; }
            if (n.Contains("speaker") || n.Contains("sound") || n.Contains("音箱")) { d.Kind = DeviceKind.Speaker; d.KindText = "音箱"; return; }
            if (n.Contains("buds") || n.Contains("pods") || n.Contains("head") || n.Contains("耳机") || n.Contains("earphone"))
            { d.Kind = DeviceKind.Headphones; d.KindText = "耳机"; return; }
        }

        /// <summary>刷新单个设备的连接/记忆状态（很快，不发起搜索）。</summary>
        private static void Refresh(BthDevice d, IntPtr hRadio)
        {
            var info = NewDeviceInfo();
            info.Address = d.Address;

            if (BluetoothGetDeviceInfo(hRadio, ref info) != ERROR_SUCCESS) return;

            d.Connected = info.fConnected != 0;
            d.Remembered = info.fRemembered != 0;
            d.Authenticated = info.fAuthenticated != 0;
            if (!string.IsNullOrWhiteSpace(info.szName)) d.Name = info.szName;
        }

        /// <summary>
        /// 发起配对。会弹出 Windows 自己的配对确认框，阻塞直到用户完成或取消。
        /// 注意：必须在带消息循环的线程（UI 线程）调用，否则系统对话框无法交互。
        /// </summary>
        public static bool Pair(IntPtr ownerHwnd, BthDevice dev, out string error)
        {
            error = null;

            IntPtr hRadio;
            IntPtr hFindRadio = FindFirstRadio(out hRadio);
            if (hFindRadio == IntPtr.Zero)
            {
                error = "未找到蓝牙适配器";
                return false;
            }

            try
            {
                var info = NewDeviceInfo();
                info.Address = dev.Address;
                // szName 是 ByValTStr(248)，超长会抛异常
                string nm = dev.Name ?? "";
                info.szName = nm.Length > 240 ? nm.Substring(0, 240) : nm;

                uint hr;
                try
                {
                    hr = BluetoothAuthenticateDeviceEx(
                        ownerHwnd, hRadio, ref info, IntPtr.Zero,
                        AUTHENTICATION_REQUIREMENTS.BLUETOOTH_AUTHENTICATION_REQUIREMENTS_PROTECTION_MITM);
                }
                catch (EntryPointNotFoundException)
                {
                    error = "当前系统未提供配对接口";
                    return false;
                }

                if (hr == ERROR_SUCCESS) return true;

                // 1223 = ERROR_CANCELLED，用户点了取消
                error = hr == 1223 ? "已取消配对" : "配对失败，错误码 " + hr;
                return false;
            }
            finally
            {
                BluetoothFindRadioClose(hFindRadio);
                CloseHandle(hRadio);
            }
        }

        private static BLUETOOTH_DEVICE_INFO NewDeviceInfo()
        {
            var info = new BLUETOOTH_DEVICE_INFO();
            info.dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO));
            return info;
        }

        private static BthDevice ToDevice(BLUETOOTH_DEVICE_INFO info)
        {
            var d = new BthDevice();
            d.Name = info.szName;
            d.Address = info.Address;
            d.ClassOfDevice = info.ulClassofDevice;
            d.Connected = info.fConnected != 0;
            d.Remembered = info.fRemembered != 0;
            d.Authenticated = info.fAuthenticated != 0;
            Classify(d);
            return d;
        }

        /// <summary>解析 Class of Device：major class 决定设备类型，minor class 细分。</summary>
        private static void Classify(BthDevice d)
        {
            uint cod = d.ClassOfDevice;
            uint major = (cod >> 8) & 0x1F;
            uint minor = (cod >> 2) & 0x3F;

            switch (major)
            {
                case 0x01:
                    d.Kind = DeviceKind.Computer;
                    d.KindText = minor == 0x03 ? "平板" : (minor == 0x01 ? "台式机" : "电脑");
                    break;

                case 0x02:
                    d.Kind = DeviceKind.Phone;
                    d.KindText = "手机";
                    break;

                case 0x04: // 音频 / 视频
                    if (minor == 0x06)
                    {
                        d.Kind = DeviceKind.Headphones;
                        d.KindText = "耳机";
                    }
                    else if (minor == 0x05)
                    {
                        d.Kind = DeviceKind.Speaker;
                        d.KindText = "音箱";
                    }
                    else if (minor == 0x01 || minor == 0x02)
                    {
                        d.Kind = DeviceKind.Headphones;
                        d.KindText = "通话耳机";
                    }
                    else if (minor == 0x07)
                    {
                        d.Kind = DeviceKind.Speaker;
                        d.KindText = "便携音频";
                    }
                    else
                    {
                        d.Kind = DeviceKind.Audio;
                        d.KindText = "音频设备";
                    }
                    break;

                case 0x05: // 外设
                    if (minor == 0x20)
                    {
                        d.Kind = DeviceKind.Mouse;
                        d.KindText = "鼠标";
                    }
                    else if (minor == 0x10)
                    {
                        d.Kind = DeviceKind.Keyboard;
                        d.KindText = "键盘";
                    }
                    else if (minor == 0x30)
                    {
                        d.Kind = DeviceKind.Keyboard;
                        d.KindText = "键鼠";
                    }
                    else if (minor == 0x01 || minor == 0x02)
                    {
                        d.Kind = DeviceKind.Mouse;
                        d.KindText = "游戏手柄";
                    }
                    else
                    {
                        d.Kind = DeviceKind.Mouse;
                        d.KindText = "外设";
                    }
                    break;

                case 0x07:
                    d.Kind = DeviceKind.Wearable;
                    d.KindText = "穿戴设备";
                    break;

                default:
                    d.Kind = DeviceKind.Unknown;
                    d.KindText = "蓝牙设备";
                    break;
            }
        }
    }
}
