using System;
using Avalonia.Threading;
using Avalonia.Automation;
using Avalonia.Controls;

namespace BthBuddy;

internal partial class BatteryMeter : StackPanel
{
    internal BatteryMeter(BthDevice device, Func<bool> current, Action<BthDevice, Action<int>> read)
    {
        InitializeComponent();
        if (!device.IsLe || !device.Connected) return;
        read(device, level =>
        {
            if (level is < 0 or > 100) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!current()) return;
                Level.Text = level + "%";
                Level.SetResourceReference(TextBlock.ForegroundProperty,
                    level <= 20 ? "Badge.Warning.Text" : "Badge.Success.Text");
                Fill.Width = 16 * level / 100d;
                Fill.SetResourceReference(Border.BackgroundProperty,
                    level <= 20 ? "Badge.Warning.Text" : "Badge.Success.Text");
                AutomationProperties.SetName(this, "电量 " + Level.Text);
                IsVisible = true;
                DeviceUI.FadeIn(this);
            });
        });
    }
}
