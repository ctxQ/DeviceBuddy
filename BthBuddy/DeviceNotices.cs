using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Layout;
using YolingOS.Avalonia;
using static BthBuddy.DeviceUI;

namespace BthBuddy;

/// <summary>只负责设备内容。桌面运行与窗口内示例使用同一份 YolingOS 刘海组件。</summary>
internal sealed class DeviceNotices
{
    private static readonly TimeSpan NewDeviceTimeout = TimeSpan.FromSeconds(10);
    private readonly NoticeIsland _queue;
    private readonly Action<BthDevice, Action<int>> _readBattery;
    private OverviewPanel _overview;

    internal DeviceNotices(NoticeIsland queue, Action<BthDevice, Action<int>> readBattery = null)
    {
        _queue = queue;
        _readBattery = readBattery ?? BatteryService.Begin;
    }

    internal NoticeCard ShowNewDevice(BthDevice device, Func<BthDevice, IntPtr, string> pair)
    {
        var name = Text(device.DisplayName, "TitleSm");
        ToolTip.SetTip(name, Description(device));
        var title = Row(1, Glyph(IconName(device.Kind), "Semantic.Info"), name);

        var accept = ActionButton(device.IsLe ? "蓝牙设置" : "配对连接", "Primary");
        var later = ActionButton("稍后");
        var actions = Row(0, Text("发现新设备", "BodySm", "Badge.Info.Text"), later, accept);
        actions.Margin = new Thickness(0, 12, 0, 0);
        var hint = Text("", "BodySm", "Text.Secondary");
        hint.IsVisible = false;
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 8, 0, 0);
        var body = new StackPanel { Children = { title, actions, hint } };
        // 组件的交互时限会在悬停或获焦时暂停。新设备使用固定时限，只在主动配对时停表。
        CancellationTokenSource deadline = null;
        void StopDeadline()
        {
            var previous = deadline;
            deadline = null;
            previous?.Cancel();
            previous?.Dispose();
        }
        var card = new NoticeCard
        {
            Label = "发现新设备 " + device.DisplayName, Content = body, IconKind = IconName(device.Kind),
            Interactive = true, LifetimeMs = 0, Size = IslandSize.Regular, Tag = "new." + device.Key,
            OnClosed = _ => StopDeadline()
        };
        async Task ExpireAsync()
        {
            StopDeadline();
            var current = deadline = new CancellationTokenSource();
            try { await Task.Delay(NewDeviceTimeout, current.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (card.IsAlive && deadline == current) card.Close();
            });
        }
        later.Click += (_, _) => card.Close();
        accept.Click += async (_, _) =>
        {
            if (!card.IsActive || !accept.IsEnabled) return;
            StopDeadline();
            accept.IsEnabled = later.IsEnabled = false;
            accept.Content = device.IsLe ? "打开中…" : "配对中…";
            hint.Text = device.IsLe ? "请在系统蓝牙设置中完成配对。" : "请在系统窗口中确认配对。";
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
            hint.IsVisible = true;
            // 先提交忙碌状态，再打开系统对话框。消息被关闭或切走时不发起操作。
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var error = card.IsActive ? TryPair(device, card, pair) : "操作已暂停，请重试。";
            if (!card.IsAlive) return;
            if (error == null) { card.Close(); return; }
            hint.Text = error;
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Badge.Warning.Text");
            accept.Content = "重试";
            accept.IsEnabled = later.IsEnabled = true;
            _ = ExpireAsync();
        };
        _queue.Push(card, replaceTagged: true);
        if (card.IsAlive) _ = ExpireAsync();
        return card;
    }

    private static string TryPair(BthDevice device, NoticeCard card, Func<BthDevice, IntPtr, string> pair)
    {
        if (pair == null) return "配对暂不可用";
        try { return pair(device, card.OwnerHandle); }
        catch (Exception ex) { Program.LogError(ex); return "配对失败，请稍后重试。"; }
    }

    internal NoticeCard ShowDeviceState(BthDevice device, bool connected, Func<BthDevice, IntPtr, string> pair)
    {
        var label = connected ? "已连接" : "已配对";
        var kind = connected ? ToastKind.Success : ToastKind.Info;
        var name = Text(device.DisplayName, bold: true);
        var state = Text(label, "Caption", connected ? "Badge.Success.Text" : "Badge.Info.Text");
        var icon = Glyph(IconName(device.Kind), "Semantic." + kind);
        var body = new Grid();
        bool canConnect = !connected && pair != null;
        var card = new NoticeCard
        {
            Label = device.DisplayName + " " + label, Content = body, IconKind = icon.Kind,
            Size = IslandSize.Regular, Kind = kind, Interactive = canConnect, Tag = "state." + device.Key
        };
        if (canConnect)
        {
            var action = ActionButton("");
            action.HorizontalAlignment = HorizontalAlignment.Stretch;
            var actionHint = device.IsLe ? "打开系统蓝牙设置" : "连接 " + device.DisplayName;
            ToolTip.SetTip(action, actionHint);
            AutomationProperties.SetName(action, actionHint);
            action.Click += (_, _) =>
            {
                if (!card.IsActive || !action.IsEnabled) return;
                action.IsEnabled = false;
                string error = TryPair(device, card, pair);
                card.Close();
                if (error != null) _queue.Show(error, ToastKind.Warning, 6000);
            };
            var row = Row(1, icon, name, state, Glyph("ArrowUpRight", small: true));
            row.IsHitTestVisible = false;
            row.Margin = new Thickness(8, 0, 8, 0);
            body.Children.Add(action);
            body.Children.Add(row);
        }
        else
        {
            var battery = new BatteryMeter(device, () => card.IsAlive, _readBattery);
            body.Children.Add(Row(1, icon, name, battery, state));
        }
        _queue.CloseByTag("new." + device.Key);
        return _queue.Push(card, replaceTagged: true);
    }

    internal NoticeCard ShowUsbDevice(SerialDevice device)
    {
        return _queue.Push(new NoticeCard
        {
            Size = IslandSize.Regular, Content = SerialRow(device), IconKind = "Usb", Label = device.Port + " 已接入",
            Tag = "usb." + device.Key, LifetimeMs = 5200
        }, replaceTagged: true);
    }

    internal NoticeCard ShowRemembered(IReadOnlyList<BthDevice> devices)
    {
        if (devices == null || devices.Count == 0) return null;
        int connected = devices.Count(d => d.Connected);
        var text = Text($"已配对 {devices.Count}  ·  已连接 {connected}", "BodySm", bold: true);
        ToolTip.SetTip(text, string.Join("\n", devices.OrderByDescending(d => d.Connected).ThenBy(d => d.DisplayName)
            .Take(8).Select(d => d.DisplayName + (d.Connected ? "  ·  已连接" : ""))) +
            (devices.Count > 8 ? $"\n还有 {devices.Count - 8} 台" : ""));
        var close = IconButton("Close", "关闭配对摘要");
        var card = new NoticeCard
        {
            Content = Row(1, Glyph("Bluetooth", "Semantic.Info"), text, close),
            Label = text.Text, Interactive = true, LifetimeMs = 12000, IconKind = "Bluetooth", Tag = "summary"
        };
        close.Click += (_, _) => card.Close();
        return _queue.Push(card, replaceTagged: true);
    }

    internal NoticeCard ShowOverview(IReadOnlyList<BthDevice> bluetooth, IReadOnlyList<SerialDevice> serial,
                                    Action scan = null, bool scanning = false, string error = null)
    {
        NoticeCard card = null;
        var panel = new OverviewPanel(() => card?.Close(), scan, () => card?.IsAlive == true, _readBattery);
        card = new NoticeCard
        {
            Label = "设备列表", Content = panel, Size = IslandSize.Wide, Interactive = true, LifetimeMs = 45000,
            IconKind = "Monitor", Tag = "overview",
            OnClosed = _ => { if (_overview == panel) _overview = null; }
        };
        panel.Update(bluetooth, serial, scanning, error);
        _queue.Push(card, replaceTagged: true);
        _overview = panel;
        return card;
    }

    internal void UpdateOverview(IReadOnlyList<BthDevice> devices, IReadOnlyList<SerialDevice> ports,
                                 bool scanning, string error) => _overview?.Update(devices, ports, scanning, error);
}
