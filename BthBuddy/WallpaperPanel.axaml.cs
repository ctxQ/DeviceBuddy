using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using YolingOS.Avalonia;

namespace BthBuddy;

internal partial class WallpaperPanel : Grid
{
    private static readonly WallpaperRule[] Rules =
        { WallpaperRule.FollowSystem, WallpaperRule.Light, WallpaperRule.Dark, WallpaperRule.Paused };
    private static readonly WallpaperLayout[] Layouts =
    {
        WallpaperLayout.Keep, WallpaperLayout.Fill, WallpaperLayout.Fit, WallpaperLayout.Stretch,
        WallpaperLayout.Center, WallpaperLayout.Tile, WallpaperLayout.Span
    };
    private readonly Func<WallpaperSettings, Task<WallpaperState>> _save;
    private readonly WallpaperSettings _defaults;
    private WindowsMode? _system;
    private bool _narrow;
    private bool _initializing;
    internal bool IsSaving { get; private set; }
    internal event Action<WallpaperState> Finished;
    internal Task Loading { get; private set; }

    internal WallpaperSettings Draft => new(Rules[Rule.SelectedIndex], Layouts[Fit.SelectedIndex],
                                             Light.Choice, Dark.Choice);

    internal WallpaperPanel(WallpaperState state, WallpaperSettings defaults,
        Func<WallpaperSettings, Task<WallpaperState>> save, Func<string> desktopPath)
    {
        InitializeComponent();
        _defaults = defaults;
        _save = save;
        // 当前桌面可能是本应用导入的副本，预览中继续显示用户原来的文件名。
        WallpaperImage ReadCurrent()
        {
            string path = desktopPath();
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (WallpaperStore.Same(path, state.Settings.Light?.Path)) return state.Settings.Light;
            if (WallpaperStore.Same(path, state.Settings.Dark?.Path)) return state.Settings.Dark;
            return WallpaperImage.FromFile(path);
        }
        Light.Configure(WindowsMode.Light, ReadCurrent);
        Dark.Configure(WindowsMode.Dark, ReadCurrent);
        Rule.ItemsSource = new[] { "跟随系统颜色", "固定浅色壁纸", "固定深色壁纸", "暂停切换" };
        Fit.ItemsSource = new[] { "沿用系统设置", "填充", "适应", "拉伸", "居中", "平铺", "跨区" };
        Rule.SelectedIndex = Array.IndexOf(Rules, state.Settings.Rule);
        Fit.SelectedIndex = Array.IndexOf(Layouts, state.Settings.Layout);
        Restore.IsVisible = defaults != null;
        Rule.SelectionChanged += (_, _) => { Message(null); Update(); };
        Fit.SelectionChanged += (_, _) => { Message(null); Update(); };
        Light.Edited += OnEdit;
        Dark.Edited += OnEdit;
        Swap.Click += (_, _) => Loading = LoadChoices(Dark.Choice, Light.Choice);
        Restore.Click += (_, _) =>
        {
            if (_defaults != null) Loading = LoadChoices(_defaults.Light, _defaults.Dark);
        };
        Apply.Click += Save;
        Cancel.Click += (_, _) => { if (!IsSaving) Finished?.Invoke(null); };
        SetSystem(state.SystemMode);
        Loading = LoadChoices(state.Settings.Light, state.Settings.Dark, state.Error);
    }

    private async Task LoadChoices(WallpaperImage light, WallpaperImage dark, string warning = null)
    {
        _initializing = true;
        Message(warning);
        await Task.WhenAll(Light.LoadAsync(light, true), Dark.LoadAsync(dark, true));
        _initializing = false;
        Update();
    }

    private void OnEdit(string error)
    {
        if (!_initializing || error != null) Message(error);
        Update();
    }

    private void Message(string message)
    {
        Feedback.Text = message ?? "";
        Feedback.IsVisible = !string.IsNullOrEmpty(message);
    }

    internal void SetSystem(WindowsMode? system)
    {
        _system = system;
        SystemIcon.Kind = system switch { WindowsMode.Dark => "Moon", WindowsMode.Light => "Sun", _ => "Monitor" };
        SystemLabel.Text = system switch
        {
            WindowsMode.Dark => "Windows 深色模式",
            WindowsMode.Light => "Windows 浅色模式",
            _ => "Windows 模式未知"
        };
        Update();
    }

    private void Update()
    {
        if (Rule.SelectedIndex < 0 || Fit.SelectedIndex < 0) return;
        var draft = Draft;
        bool follow = draft.Rule == WallpaperRule.FollowSystem;
        var target = draft.Target(_system);
        Light.Highlight(target == WindowsMode.Light, follow, draft.Layout);
        Dark.Highlight(target == WindowsMode.Dark, follow, draft.Layout);
        var busy = Light.IsBusy || Dark.IsBusy || _initializing || IsSaving;
        Swap.IsEnabled = !busy && (Light.Choice != null || Dark.Choice != null);
        Restore.IsEnabled = !busy;
        Fit.IsEnabled = draft.Rule != WallpaperRule.Paused;
        Apply.Content = IsSaving ? "正在保存…" : draft.Rule == WallpaperRule.Paused ? "保存设置" : "保存并应用";
        string invalid = draft.ValidationError();
        Apply.IsEnabled = !busy && invalid == null;
        Hint.Text = invalid ?? draft.Rule switch
        {
            WallpaperRule.FollowSystem => "Windows 切换浅色或深色模式时，自动更换所有显示器的壁纸。",
            WallpaperRule.Light => "所有显示器使用浅色壁纸，Windows 切换模式时保持不变。",
            WallpaperRule.Dark => "所有显示器使用深色壁纸，Windows 切换模式时保持不变。",
            _ => "仅保存选图，保留当前桌面。恢复跟随系统后才会自动切换。"
        };
    }

    private async void Save(object sender, RoutedEventArgs args)
    {
        if (IsSaving || !Apply.IsEnabled) return;
        IsSaving = true;
        Editor.IsEnabled = false;
        Message(null);
        Update();
        WallpaperState saved = null;
        try
        {
            saved = await _save(Draft);
            if (saved.Error != null)
            {
                await LoadChoices(saved.Settings.Light, saved.Settings.Dark, "设置已保存。" + saved.Error);
                saved = null;
            }
        }
        catch (Exception ex)
        {
            if (ex is InvalidDataException or FileNotFoundException) Message(ex.Message);
            else
            {
                Program.LogError(ex);
                Message("未能保存壁纸设置，请检查文件权限和磁盘空间。");
            }
        }
        finally
        {
            IsSaving = false;
            Editor.IsEnabled = true;
            Update();
        }
        if (saved != null) Finished?.Invoke(saved);
    }

    private void Reflow(object sender, SizeChangedEventArgs args)
    {
        bool narrow = args.NewSize.Width < 600;
        if (narrow == _narrow) return;
        _narrow = narrow;
        SetColumnSpan(Light, narrow ? 2 : 1);
        SetColumnSpan(Dark, narrow ? 2 : 1);
        SetColumn(Dark, narrow ? 0 : 1);
        SetRow(Dark, narrow ? 1 : 0);
        Light.Margin = narrow ? new Thickness(0) : new Thickness(0, 0, 8, 0);
        Dark.Margin = narrow ? new Thickness(0, 16, 0, 0) : new Thickness(8, 0, 0, 0);
        SwapText.IsVisible = RestoreText.IsVisible = !narrow;
    }
}

internal sealed class WallpaperWindow : Window
{
    internal WallpaperPanel Panel { get; }

    internal WallpaperWindow(WallpaperState state, WallpaperSettings defaults,
        Func<WallpaperSettings, Task<WallpaperState>> save, Func<string> desktopPath, bool preview = false)
    {
        Classes.Add("yoling");
        Title = preview ? "壁纸设置预览 · 设备助手" : "壁纸设置 · 设备助手";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SizeToContent = SizeToContent.Height;
        var screen = Screens.Primary;
        double width = screen is null ? 768 : screen.WorkingArea.Width / screen.Scaling;
        double height = screen is null ? 800 : screen.WorkingArea.Height / screen.Scaling;
        MaxHeight = Math.Max(240, height - 56);
        MinHeight = Math.Min(MaxHeight, 400);
        MinWidth = Math.Min(width, 456);
        Width = Math.Min(width, 768);
        Content = Panel = new WallpaperPanel(state, defaults, save, desktopPath);
        Panel.Finished += saved =>
        {
            Close();
            if (saved != null)
                NoticeIsland.Desktop.Show(preview ? "预览结束，桌面保持不变" :
                    saved.Settings.Rule == WallpaperRule.Paused ? "已暂停壁纸切换" : "桌面壁纸设置已应用", ToastKind.Success);
        };
        Closing += (_, e) => { if (Panel.IsSaving) e.Cancel = true; };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !Panel.IsSaving)
            {
                Close();
                e.Handled = true;
            }
        };
        Opened += (_, _) => DeviceUI.FadeIn(Panel);
        Closed += (_, _) => { Panel.Light.Release(); Panel.Dark.Release(); };
    }
}
