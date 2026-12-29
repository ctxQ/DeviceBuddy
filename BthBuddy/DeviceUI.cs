using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using YolingOS.Avalonia;

namespace BthBuddy;

/// <summary>业务信息与 YolingOS 语义键的映射。属性保留动态资源引用以便运行中切换主题。</summary>
internal static class DeviceUI
{
    internal static void SetResourceReference(this AvaloniaObject owner, AvaloniaProperty property, string key)
        => owner.Bind(property, new DynamicResourceExtension(key));

    internal static string IconName(DeviceKind kind) => kind switch
    {
        DeviceKind.Headphones => "Headphones",
        DeviceKind.Speaker => "Speaker",
        DeviceKind.Mouse => "Mouse",
        DeviceKind.Keyboard => "Keyboard",
        DeviceKind.Phone => "Phone",
        DeviceKind.Computer => "Monitor",
        DeviceKind.Wearable => "Watch",
        DeviceKind.Audio => "Music",
        _ => "Bluetooth"
    };

    internal static string Description(BthDevice d) =>
        string.Join("  ·  ", new[] { d.DisplayName, d.KindText, d.IsLe ? "BLE" : null, d.AddressText }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

    internal static Icon Glyph(string kind, string stroke = "Text.Secondary", bool small = false)
    {
        var icon = new Icon { Kind = kind, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Icon.SizeProperty, small ? "LyL.Icon.Small" : "LyL.Icon.Regular");
        if (stroke != null) icon.SetResourceReference(Icon.StrokeProperty, stroke);
        return icon;
    }

    internal static TextBlock Text(string text, string style = "Body", string color = "Text.Primary",
                                   bool bold = false, bool mono = false)
    {
        var label = new TextBlock
        {
            Text = text ?? "", VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.FontSizeProperty, "LyL.Type." + style);
        label.SetResourceReference(TextBlock.ForegroundProperty, color);
        if (bold || style == "TitleSm") label.FontWeight = FontWeight.SemiBold;
        if (mono) label.SetResourceReference(TextBlock.FontFamilyProperty, "LyL.Font.Mono");
        return label;
    }

    internal static Button ActionButton(string title, string style = "Ghost")
    {
        var button = new Button { Content = title, VerticalAlignment = VerticalAlignment.Center };
        button.Classes.AddRange(new[] { "yoling", "compact", style.ToLowerInvariant() });
        return button;
    }

    internal static Button IconButton(string kind, string title)
    {
        var button = new Button
        {
            Content = Glyph(kind, stroke: null, small: true), VerticalAlignment = VerticalAlignment.Center
        };
        button.Classes.AddRange(new[] { "yoling", "icon" });
        ToolTip.SetTip(button, title);
        AutomationProperties.SetName(button, title);
        return button;
    }

    // 仅名称列伸缩，端口、状态和电量始终留出足够宽度。
    internal static Grid Row(int flexibleColumn, params Control[] parts)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        for (int i = 0; i < parts.Length; ++i)
        {
            var part = parts[i];
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = i == flexibleColumn ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
            });
            Grid.SetColumn(part, i);
            grid.Children.Add(part);
        }
        return grid;
    }

    internal static Grid SerialRow(SerialDevice device)
    {
        var description = string.IsNullOrWhiteSpace(device.Chip) ? device.Description : device.Chip;
        var id = Text(device.VidPid, "Caption", "Text.Secondary", mono: true);
        if (string.IsNullOrWhiteSpace(device.VidPid)) id.IsVisible = false;
        var grid = Row(2, Glyph("Usb", "Semantic.Info"), Text(device.Port, bold: true),
            Text(description, "BodySm", "Text.Secondary"), id);
        ToolTip.SetTip(grid, string.Join("  ·  ", new[] { device.Port, description, device.Vendor, device.VidPid }
            .Where(s => !string.IsNullOrWhiteSpace(s) && s != "未知厂商")));
        return grid;
    }

    internal static void FadeIn(Control element) => ControlMotion.Enter(element);
}
