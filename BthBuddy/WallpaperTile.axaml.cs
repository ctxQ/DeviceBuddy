using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System.Linq;

namespace BthBuddy;

internal partial class WallpaperTile : Grid
{
    private int _version;
    private WallpaperLayout _layout;
    private Func<WallpaperImage> _currentWallpaper;
    internal WallpaperImage Choice { get; private set; }
    internal WallpaperPreview Thumbnail { get; private set; }
    internal bool IsBusy { get; private set; }
    internal event Action<string> Edited;

    public WallpaperTile()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, CheckDrop);
        AddHandler(DragDrop.DragLeaveEvent, LeaveDrop);
        AddHandler(DragDrop.DropEvent, ReceiveDrop);
    }

    internal void Release()
    {
        ++_version;
        Picture.Background = null;
        Thumbnail?.Dispose();
        Thumbnail = null;
    }

    internal void Configure(WindowsMode mode, Func<WallpaperImage> currentWallpaper)
    {
        _currentWallpaper = currentWallpaper;
        Heading.Text = mode == WindowsMode.Light ? "浅色壁纸" : "深色壁纸";
        ModeIcon.Kind = mode == WindowsMode.Light ? "Sun" : "Moon";
        AutomationProperties.SetName(Choose, "选择" + Heading.Text);
        AutomationProperties.SetName(Remove, "移除" + Heading.Text);
        AutomationProperties.SetName(FromDesktop, "用当前桌面作为" + Heading.Text);
    }

    internal void Highlight(bool selected, bool follow, WallpaperLayout layout)
    {
        Selected.Text = follow ? "当前模式" : "固定使用";
        Selected.IsVisible = selected;
        Card.ShowAccentLine = selected;
        _layout = layout;
        if (Picture.Background is ImageBrush brush) brush.Stretch = StretchMode;
    }

    private Stretch StretchMode => _layout switch
    {
        WallpaperLayout.Fit or WallpaperLayout.Center or WallpaperLayout.Tile => Stretch.Uniform,
        WallpaperLayout.Stretch => Stretch.Fill,
        _ => Stretch.UniformToFill
    };

    private void Render(WallpaperImage image, WallpaperPreview preview)
    {
        Choice = image;
        var previous = Thumbnail;
        Thumbnail = preview;
        Picture.Background = preview == null ? null :
            new ImageBrush(preview.Image) { Stretch = StretchMode, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
        previous?.Dispose();
        Placeholder.IsVisible = preview == null;
        PlaceholderText.Text = image == null ? "选择或拖入图片" : "图片不可用，请重新选择";
        Remove.IsVisible = image != null;
        FileLabel.Text = image?.Name ?? "JPG、PNG 或 BMP";
        ToolTip.SetTip(FileLabel, image?.Path);
        Resolution.Text = preview == null ? "" : $"{preview.Width} × {preview.Height}";
    }

    internal async Task LoadAsync(WallpaperImage image, bool initial = false)
    {
        int version = ++_version;
        IsBusy = image != null;
        Edited?.Invoke(null);
        string error = null;
        try
        {
            var preview = image == null ? null : await Task.Run(() => WallpaperPreview.Read(image.Path));
            if (version == _version) Render(image, preview);
            else preview?.Dispose();
        }
        catch (Exception ex)
        {
            if (version != _version) return;
            if (initial) Render(image, null);
            error = Heading.Text + " · " + (ex is InvalidDataException or FileNotFoundException ?
                ex.Message : "无法打开这张图片，请检查文件和读取权限。");
        }
        finally
        {
            if (version == _version) { IsBusy = false; Edited?.Invoke(error); }
        }
    }

    private async void Browse(object sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this);
        if (owner == null) return;
        try
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择" + Heading.Text,
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("图片") { Patterns = WallpaperPreview.Formats.Split(';') }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path && owner == TopLevel.GetTopLevel(this))
                await LoadAsync(WallpaperImage.FromFile(path));
        }
        catch (Exception ex)
        {
            Program.LogError(ex);
            Edited?.Invoke("无法打开文件选择器，请尝试拖入图片。");
        }
    }

    private void Clear(object sender, RoutedEventArgs e) => _ = LoadAsync(null);

    private async void PickDesktop(object sender, RoutedEventArgs e)
    {
        int version = ++_version;
        IsBusy = true;
        Edited?.Invoke(null);
        try
        {
            var current = await Task.Run(_currentWallpaper);
            if (version != _version) return;
            if (current == null) throw new InvalidOperationException();
            await LoadAsync(current);
        }
        catch
        {
            if (version != _version) return;
            IsBusy = false;
            Edited?.Invoke("无法获取单张桌面图片。多屏使用不同壁纸或开启幻灯片时，请直接选图。");
        }
    }

    private static string DropPath(DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles()?.Take(2).ToArray();
        return files is { Length: 1 } && files[0].TryGetLocalPath() is string file && WallpaperPreview.Supports(file)
            ? file : null;
    }

    private void CheckDrop(object sender, DragEventArgs e)
    {
        bool valid = DropPath(e) != null;
        e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
        Rim.SetResourceReference(Border.BorderBrushProperty, valid ? "Brand.Accent" : "Border.Control");
        e.Handled = true;
    }

    private void LeaveDrop(object sender, DragEventArgs e) =>
        Rim.SetResourceReference(Border.BorderBrushProperty, "Border.Control");

    private void ReceiveDrop(object sender, DragEventArgs e)
    {
        LeaveDrop(sender, e);
        string file = DropPath(e);
        if (file == null) Edited?.Invoke("请一次拖入一张 JPG、PNG 或 BMP 图片。");
        else _ = LoadAsync(WallpaperImage.FromFile(file));
        e.Handled = true;
    }
}
