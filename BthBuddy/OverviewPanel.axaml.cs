using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using YolingOS.Avalonia;
using static BthBuddy.DeviceUI;

namespace BthBuddy;

internal partial class OverviewPanel : StackPanel
{
    private readonly Action<BthDevice, Action<int>> _readBattery;
    private readonly Func<bool> _isAlive;
    private (string, string, string, bool, bool, bool, DeviceKind)[] _previous;
    private (string, string, string, string, string)[] _lastPorts;
    private int _revision;

    internal OverviewPanel(Action close, Action scan, Func<bool> alive, Action<BthDevice, Action<int>> read)
    {
        InitializeComponent();
        _readBattery = read;
        _isAlive = alive;
        CloseButton.Click += (_, _) => close();
        RefreshButton.Click += (_, _) => scan?.Invoke();
        if (scan == null) RefreshButton.IsVisible = false;
        Disclosure.IsCheckedChanged += (_, _) =>
        {
            Paired.IsVisible = Disclosure.IsChecked == true;
            Chevron.Kind = Paired.IsVisible ? "ChevronUp" : "ChevronDown";
            if (Paired.IsVisible) FadeIn(Paired);
        };
        // 小工作区也能看到顶部操作与两类设备。长列表各自滚动。
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window window || window.Screens.Primary is not { } screen) return;
            double room = Math.Max(96, screen.WorkingArea.Height / screen.Scaling - 208);
            BluetoothScroll.MaxHeight = Math.Min(268, room * 2 / 3);
            UsbScroll.MaxHeight = Math.Min(112, room / 3);
        };
    }

    internal void Update(IReadOnlyList<BthDevice> devices, IReadOnlyList<SerialDevice> ports,
                         bool scanning, string error)
    {
        int online = devices.Count(d => d.Connected);
        Summary.Text = scanning ? "正在扫描附近设备…" : $"蓝牙 {online}/{devices.Count}  ·  串口 {ports.Count}";
        ToolTip.SetTip(Summary, $"蓝牙已连接 {online} 台，共 {devices.Count} 台。USB 串口 {ports.Count} 个。");
        RefreshButton.IsEnabled = !scanning;
        Message.Text = error;
        Message.IsVisible = !string.IsNullOrWhiteSpace(error);
        EmptyBluetooth.Text = scanning ? "正在搜索蓝牙设备…" :
            devices.Count == 0 ? "未发现蓝牙设备" : "暂无已连接的蓝牙设备";
        EmptyBluetooth.IsVisible = !devices.Any(d => d.Connected || !(d.Remembered || d.Authenticated)) && !Message.IsVisible;
        EmptySerial.IsVisible = ports.Count == 0;

        // 轮询每两秒返回新对象。仅在可见数据变化时重建行，保留用户的展开状态和滚动位置。
        var ordered = devices.OrderByDescending(d => d.Connected).ThenBy(d => d.DisplayName).ThenBy(d => d.Key).ToList();
        var snapshot = ordered.Select(d => (d.Key, d.DisplayName, d.KindText, d.Connected, d.IsLe, d.Remembered, d.Kind)).ToArray();
        if (_previous == null || !_previous.SequenceEqual(snapshot))
        {
            _previous = snapshot;
            int revision = ++_revision;
            Online.Children.Clear();
            Paired.Children.Clear();
            foreach (var device in ordered)
            {
                bool connected = device.Connected;
                var icon = Glyph(IconName(device.Kind), connected ? "Semantic.Success" : "Text.Secondary");
                var name = Text(device.DisplayName, "Body", connected ? "Text.Primary" : "Text.Secondary");
                ToolTip.SetTip(name, Description(device));
                bool paired = device.Remembered || device.Authenticated;
                var state = connected ? "已连接" : paired ? "已配对" : "未配对";
                var battery = new BatteryMeter(device, () => revision == _revision && _isAlive(), _readBattery);
                Control status = connected
                    ? new StatusBadge { Kind = BadgeKind.Success, Text = state, VerticalAlignment = VerticalAlignment.Center }
                    : Text(state, "Caption", paired ? "Text.Secondary" : "Badge.Info.Text");
                var row = Row(1, icon, name, battery, status);
                row.MinHeight = 36;
                (connected || !paired ? Online : Paired).Children.Add(row);
            }
            int offline = Paired.Children.Count;
            Disclosure.IsVisible = offline > 0;
            PairedCount.Text = offline + " 台";
            if (offline == 0) Disclosure.IsChecked = false;
        }

        var serial = ports.OrderBy(p => p.PortNumber).ToList();
        var portSnapshot = serial.Select(p => (p.Key, p.Chip, p.Description, p.VidPid, p.Vendor)).ToArray();
        if (_lastPorts == null || !_lastPorts.SequenceEqual(portSnapshot))
        {
            _lastPorts = portSnapshot;
            Ports.Children.Clear();
            foreach (var device in serial)
            {
                var row = SerialRow(device);
                row.MinHeight = 36;
                Ports.Children.Add(row);
            }
        }
    }
}
