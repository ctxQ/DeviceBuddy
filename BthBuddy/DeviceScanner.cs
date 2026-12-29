using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BthBuddy
{
    /// <summary>一个已连接的串口设备。</summary>
    internal sealed class SerialDevice
    {
        public string Port;          // COM3
        public int PortNumber;       // 3
        public string Description;   // USB-SERIAL CH340
        public string Chip;          // CH340
        public string Vendor;        // 沁恒 WCH
        public string VidPid;        // 1A86:7523
        public string InstanceId;    // USB\VID_1A86&PID_7523\<serial>
        public bool IsUsb = true;

        public string Key { get { return Port + "|" + InstanceId; } }
    }

    /// <summary>从注册表枚举当前串口，并识别 USB 转串口芯片型号。</summary>
    internal static class DeviceScanner
    {
        private const string UsbEnumPath = @"SYSTEM\CurrentControlSet\Enum\USB";
        private const string SerialCommPath = @"HARDWARE\DEVICEMAP\SERIALCOMM";

        // VID:PID -> "芯片名|厂商"
        private static readonly Dictionary<string, string> KnownChips =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "1A86:7523", "CH340|沁恒 WCH" },
                { "1A86:5523", "CH341|沁恒 WCH" },
                { "1A86:7522", "CH340K|沁恒 WCH" },
                { "1A86:55D3", "CH343|沁恒 WCH" },
                { "1A86:55D4", "CH9102|沁恒 WCH" },
                { "1A86:55D5", "CH9101|沁恒 WCH" },
                { "1A86:7524", "CH341|沁恒 WCH" },
                { "10C4:EA60", "CP2102|Silicon Labs" },
                { "10C4:EA70", "CP2105|Silicon Labs" },
                { "10C4:EA71", "CP2108|Silicon Labs" },
                { "10C4:EA61", "CP210x|Silicon Labs" },
                { "0403:6001", "FT232R|FTDI" },
                { "0403:6010", "FT2232|FTDI" },
                { "0403:6011", "FT4232|FTDI" },
                { "0403:6014", "FT232H|FTDI" },
                { "0403:6015", "FT230X|FTDI" },
                { "067B:2303", "PL2303|Prolific" },
                { "067B:23A3", "PL2303G|Prolific" },
                { "067B:23D3", "PL2303GL|Prolific" },
                { "0483:5740", "STM32 VCP|ST" },
                { "1E30:5740", "AT32 VCP|Artery" },
                { "239A:80xx", "Adafruit|Adafruit" },
                { "2E8A:0005", "Pico VCP|Raspberry Pi" },
                { "303A:1001", "ESP32-S3 VCP|Espressif" },
                { "2341:0043", "Arduino Uno|Arduino" },
            };

        // VID -> 厂商（精确 VID:PID 命中不到时兜底）
        private static readonly Dictionary<string, string> VendorByVid =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "1A86", "沁恒 WCH" },
                { "10C4", "Silicon Labs" },
                { "0403", "FTDI" },
                { "067B", "Prolific" },
                { "0483", "ST" },
                { "1E30", "Artery" },
                { "2341", "Arduino" },
                { "2E8A", "Raspberry Pi" },
                { "303A", "Espressif" },
                { "239A", "Adafruit" },
            };

        /// <summary>枚举当前串口设备。includeNonUsb=true 时把主板/虚拟串口也带上。</summary>
        public static List<SerialDevice> Enumerate(bool includeNonUsb)
        {
            // HARDWARE\DEVICEMAP\SERIALCOMM 只登记「当前在线」的串口，
            // 用它来过滤 Enum\USB 里的历史设备记录（拔掉的设备键仍在，但不在 SERIALCOMM 里）。
            Dictionary<string, string> livePorts = ReadLivePorts();

            var list = new List<SerialDevice>();
            try
            {
                ScanUsb(list, livePorts);
            }
            catch (Exception ex)
            {
                // 绝不能静默吞掉：曾因芯片映射表重复 key 抛出 TypeInitializationException，
                // 被这里吞掉后表现为「插了设备什么都不显示」。
                Program.LogError(ex);
            }

            if (includeNonUsb)
            {
                try
                {
                    ScanOtherSerialPorts(list, livePorts);
                }
                catch (Exception ex)
                {
                    Program.LogError(ex);
                }
            }

            return list
                .GroupBy(d => d.Port, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(d => d.PortNumber)
                .ThenBy(d => d.Port, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>当前在线的串口：COM 名 -> 设备路径。读取失败返回 null。</summary>
        private static Dictionary<string, string> ReadLivePorts()
        {
            try
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using (var k = Registry.LocalMachine.OpenSubKey(SerialCommPath))
                {
                    if (k == null) return map;

                    foreach (var name in k.GetValueNames())
                    {
                        var port = NormalizeLivePort(k.GetValue(name) as string);
                        if (port == null) continue;
                        if (!map.ContainsKey(port)) map[port] = name;
                    }
                }
                return map;
            }
            catch
            {
                return null; // 读不到就不做在线校验（总比什么都不显示强）
            }
        }

        /// <summary>
        /// SERIALCOMM 里的端口名并不一定干净，必须先洗一遍再用。
        ///
        /// 实测：Silicon Labs 的 CP210x 驱动（silabser）写的是 REG_SZ，但长度传成了
        /// 258 字节 —— 真正的内容 "COM8\0" 只占 10 字节，后面 248 字节是未初始化的栈
        /// 内存（里面还能看到 "SLAB" 字样），连结尾的 \0 都没有。Python 的 winreg 读到
        /// 第一个 \0 就停，所以看着正常；.NET 的 RegistryKey.GetValue 会把整段都转成
        /// 字符串，于是拿到 "COM8 鄴￿…"。
        /// 这个脏 key 拿去和 Enum\USB 里的 PortName 比对永远不相等，设备就被误判成
        /// "已经拔掉"而被过滤掉 —— 表现就是插着设备却什么都不显示。
        /// </summary>
        private static string NormalizeLivePort(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;

            int nul = raw.IndexOf('\0');
            if (nul >= 0) raw = raw.Substring(0, nul);

            // 正常情况就是 COMx；取开头那段合法字符，天然把各种尾巴垃圾挡掉
            var m = Regex.Match(raw, @"^\s*(COM\d+)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant();

            // 非 COM 的别名（com0com 的 CNCA0 / CNCB0 之类）
            var alias = Regex.Match(raw, @"^[A-Za-z0-9]+");
            return alias.Success ? alias.Value.ToUpperInvariant() : null;
        }

        private static void ScanUsb(List<SerialDevice> list, Dictionary<string, string> livePorts)
        {
            using (var usb = Registry.LocalMachine.OpenSubKey(UsbEnumPath))
            {
                if (usb == null) return;

                foreach (var vidPidKeyName in usb.GetSubKeyNames()) // VID_1A86&PID_7523
                {
                    var m = Regex.Match(vidPidKeyName, @"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})");
                    if (!m.Success) continue;

                    string vid = m.Groups[1].Value.ToUpperInvariant();
                    string pid = m.Groups[2].Value.ToUpperInvariant();

                    using (var devKey = usb.OpenSubKey(vidPidKeyName))
                    {
                        if (devKey == null) continue;

                        foreach (var instName in devKey.GetSubKeyNames())
                        {
                            using (var inst = devKey.OpenSubKey(instName))
                            {
                                if (inst == null) continue;

                                string port = null;
                                using (var dp = inst.OpenSubKey("Device Parameters"))
                                {
                                    port = dp?.GetValue("PortName") as string;
                                }
                                if (string.IsNullOrWhiteSpace(port)) continue;

                                // 同一个驱动连 PortName 都可能带垃圾，统一走一遍清洗
                                port = NormalizeLivePort(port);
                                if (port == null) continue;
                                if (!port.StartsWith("COM", StringComparison.OrdinalIgnoreCase)) continue;

                                // 关键：只保留当前真正在线的串口
                                if (livePorts != null && !livePorts.ContainsKey(port)) continue;

                                string friendly = inst.GetValue("FriendlyName") as string;
                                string desc = inst.GetValue("DeviceDesc") as string;
                                string text = CleanDescription(string.IsNullOrWhiteSpace(friendly) ? desc : friendly);

                                string chip, vendor;
                                ResolveChip(vid, pid, text, out chip, out vendor);

                                list.Add(new SerialDevice
                                {
                                    Port = port,
                                    PortNumber = ExtractPortNumber(port),
                                    Description = CompactDescription(text, chip, vendor),
                                    Chip = chip,
                                    Vendor = vendor,
                                    VidPid = vid + ":" + pid,
                                    InstanceId = @"USB\" + vidPidKeyName + @"\" + instName,
                                    IsUsb = true,
                                });
                            }
                        }
                    }
                }
            }
        }

        private static void ScanOtherSerialPorts(List<SerialDevice> list, Dictionary<string, string> livePorts)
        {
            if (livePorts == null) return;

            foreach (var kv in livePorts)
            {
                var port = kv.Key;
                if (!port.StartsWith("COM", StringComparison.OrdinalIgnoreCase)) continue; // 排除 com0com 的 CNCA0 之类别名
                if (list.Any(d => string.Equals(d.Port, port, StringComparison.OrdinalIgnoreCase))) continue;

                list.Add(new SerialDevice
                {
                    Port = port,
                    PortNumber = ExtractPortNumber(port),
                    Description = FriendlyFromPath(kv.Value),
                    Chip = "非 USB",
                    Vendor = "主板 / 虚拟串口",
                    VidPid = "----:----",
                    InstanceId = kv.Value,
                    IsUsb = false,
                });
            }
        }

        private static string FriendlyFromPath(string devicePath)
        {
            if (string.IsNullOrWhiteSpace(devicePath)) return "其它串口";
            if (devicePath.IndexOf("BthModem", StringComparison.OrdinalIgnoreCase) >= 0) return "蓝牙串口";
            if (devicePath.IndexOf("com0com", StringComparison.OrdinalIgnoreCase) >= 0) return "com0com 虚拟串口";
            return "其它串口";
        }

        private static void ResolveChip(string vid, string pid, string text, out string chip, out string vendor)
        {
            chip = null;
            vendor = null;

            string exact = vid + ":" + pid;
            string hit;
            if (KnownChips.TryGetValue(exact, out hit))
            {
                var parts = hit.Split('|');
                chip = parts[0];
                vendor = parts.Length > 1 ? parts[1] : null;
            }

            // 描述文本里的关键字兜底（驱动可能给出比 VID:PID 更准确的名字）
            if (string.IsNullOrEmpty(chip) && !string.IsNullOrEmpty(text))
            {
                string[] keys = { "CH9102", "CH343", "CH341", "CH340", "CP2105", "CP2108", "CP210", "FT232", "FT2232", "FT4232", "PL2303", "CDC", "ACM", "VCP" };
                foreach (var key in keys)
                {
                    if (text.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        chip = key;
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(vendor))
            {
                string v;
                if (VendorByVid.TryGetValue(vid, out v)) vendor = v;
            }

            if (string.IsNullOrEmpty(chip)) chip = "USB 串口";
            if (string.IsNullOrEmpty(vendor)) vendor = "未知厂商";
        }

        private static string CleanDescription(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";

            string s = raw.Trim();

            // 未展开的本地化引用：@wdm_usb.inf,%pid_7523.devicedesc%;USB-SERIAL CH340
            if (s.StartsWith("@", StringComparison.Ordinal))
            {
                int semi = s.LastIndexOf(';');
                if (semi >= 0 && semi < s.Length - 1) s = s.Substring(semi + 1);
                else
                {
                    // @x.inf,%name%  -> 取 %name% 的可读部分
                    var mm = Regex.Match(s, @"%([^%]+)%");
                    s = mm.Success ? mm.Groups[1].Value.Replace('_', ' ') : s;
                }
            }

            s = Regex.Replace(s, @"\s*\(COM\d+\)\s*$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^USB\s+", "", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        /// <summary>
        /// 精简描述：注册表里的名字往往又长又冗余（例如 "Prolific PL2303GL USB Serial COM Port"），
        /// 面板宽度放不下，去掉通用尾巴；如果精简后看不出芯片型号，补上「厂商 + 芯片」。
        /// </summary>
        private static string CompactDescription(string desc, string chip, string vendor)
        {
            if (string.IsNullOrWhiteSpace(desc))
                return string.IsNullOrEmpty(chip) ? "USB Serial Device" : chip;

            string s = desc.Trim();

            s = Regex.Replace(s,
                @"\s+(USB\s*[-]?\s*to\s*[-]?\s*(UART|Serial)\s*(Bridge)?|USB\s*Serial\s*(COM\s*Port)?|USB\s*(COM\s*Port)?|Comm(unications)?\s*Port|COM\s*Port|Serial\s*(Port|COM\s*Port))\s*$",
                "", RegexOptions.IgnoreCase).Trim();

            if (!string.IsNullOrEmpty(chip) && chip != "USB 串口"
                && s.IndexOf(chip, StringComparison.OrdinalIgnoreCase) < 0)
            {
                s = string.IsNullOrWhiteSpace(vendor) || vendor == "未知厂商" ? chip : vendor + " " + chip;
            }

            if (s.Length > 22 && !string.IsNullOrEmpty(chip)) return chip;

            return string.IsNullOrWhiteSpace(s) ? desc : s;
        }

        private static int ExtractPortNumber(string port)        {
            var m = Regex.Match(port ?? "", @"(\d+)");
            int n;
            return m.Success && int.TryParse(m.Groups[1].Value, out n) ? n : int.MaxValue;
        }
    }
}
