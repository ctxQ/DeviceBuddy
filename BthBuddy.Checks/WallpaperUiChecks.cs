using BthBuddy;
using YolingOS.Avalonia;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

internal static partial class Checks
{
    private static WallpaperSettings _photos;

    private static WallpaperSettings WallpaperPhotos(string folder)
    {
        if (folder != null)
            return new(WallpaperRule.FollowSystem, WallpaperLayout.Keep,
                WallpaperImage.FromFile(Path.Combine(folder, "Light.png")),
                WallpaperImage.FromFile(Path.Combine(folder, "Dark.jpg")));
        var windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web", "Wallpaper");
        var pair = Directory.EnumerateFiles(windows, "*.jpg", SearchOption.AllDirectories).Take(2).ToArray();
        return new(WallpaperRule.FollowSystem, WallpaperLayout.Keep,
            WallpaperImage.FromFile(pair[0]), WallpaperImage.FromFile(pair[1]));
    }

    private static void Until(Func<bool> ready, string label, int limit = 9000)
    {
        var stop = Stopwatch.StartNew();
        while (!ready() && stop.ElapsedMilliseconds < limit) Wait(20);
        Check(ready(), label);
    }

    private static void Complete(Task task)
    {
        Until(() => task.IsCompleted, "async task completed");
        task.GetAwaiter().GetResult();
    }

    private static int VerifyLiveEditor(Application app, WallpaperSettings photos)
    {
        using var temp = new TemporaryWallpapers();
        var current = temp.Store.Save(photos);
        var colors = new Colors { Mode = (int)WindowsMode.Dark };
        var desktop = new Desktop();
        using var service = new WallpaperService(temp.Store, colors, desktop, settleMs: 60);
        service.Start();
        Until(() => desktop.Writes.Count == 1, "background initial choice");
        var window = new WallpaperWindow(service.State, photos, service.SaveAsync,
            () => desktop.Read().Path, preview: true);
        void Update(WallpaperState s) => Dispatcher.UIThread.Post(() => window.Panel.SetSystem(s.SystemMode));
        service.Changed += Update;
        window.Show();
        Complete(window.Panel.Loading);
        Wait(320);
        var panel = window.Panel;
        Check(window.IsVisible && window.Bounds.Height >= window.MinHeight && window.Bounds.Height <= window.MaxHeight,
            "real wallpaper window size");
        Check(panel.Apply.IsVisible && panel.Apply.TranslatePoint(new Point(), window)?.Y > 100 &&
              panel.Dark.Thumbnail != null && panel.Light.Thumbnail != null, "real preview cards");
        Check(panel.Dark.Selected.IsVisible && panel.Draft == current && panel.Apply.IsEnabled, "live initial state");
        Click(panel.Dark.FromDesktop);
        Until(() => !panel.Dark.IsBusy, "desktop preview refreshed");
        Check(panel.Dark.Choice == current.Dark, "current wallpaper retains the original name");
        panel.Rule.IsDropDownOpen = true;
        Wait(180);
        Check(panel.Rule.IsDropDownOpen && panel.Rule.Items.Count == 4 && panel.Fit.Items.Count == 7, "options accessible");
        panel.Rule.IsDropDownOpen = false;
        window.SizeToContent = SizeToContent.Manual;
        window.Width = window.MinWidth;
        window.Height = Math.Min(window.MaxHeight, 440);
        Wait(200);
        Check(Grid.GetRow(panel.Dark) == 1 &&
            Find<ScrollViewer>(panel).Any(s => s.Extent.Height - s.Viewport.Height > 80), "short display scrolls");
        Check(panel.Tools.Bounds.Width + panel.Cancel.Bounds.Width + panel.Apply.Bounds.Width + 8 <= panel.Editor.Bounds.Width,
            "footer actions do not overlap");
        Theme.SetTheme(ThemeKind.Light);
        window.Width = 720;
        window.SizeToContent = SizeToContent.Height;
        Wait(210);
        Check(panel.Background == app.FindResource(app.ActualThemeVariant, "Brush.Bg.Void") && panel.Dark.Selected.IsVisible,
            "app theme does not switch wallpaper");
        Click(panel.Swap);
        Complete(panel.Loading);
        colors.Signal(WindowsMode.Light);
        Until(() => panel.Light.Selected.IsVisible && desktop.Writes.Count == 2, "color notification updates live UI");
        Check(panel.Draft.Light == current.Dark && desktop.Read().Path == current.Light.Path,
              "uncommitted edit independent of live OS change");
        panel.Fit.SelectedIndex = 1;
        Click(panel.Apply);
        Until(() => !window.IsVisible, "successful apply closes editor");
        service.Changed -= Update;
        var persisted = temp.Store.Load();
        Check(desktop.Writes.Count == 3 && desktop.Read().Path == current.Dark.Path &&
              desktop.Read().Layout == WallpaperLayout.Fill && persisted.Light == current.Dark,
            "apply goes through UI, file store and worker once");
        var reopen = new WallpaperWindow(service.State, photos, service.SaveAsync,
            () => desktop.Read().Path, preview: true);
        reopen.Show();
        Complete(reopen.Panel.Loading);
        Check(reopen.Panel.Draft == persisted, "settings survive reopen");
        Click(reopen.Panel.Restore);
        Complete(reopen.Panel.Loading);
        Click(reopen.Panel.Cancel);
        Check(!reopen.IsVisible && desktop.Writes.Count == 3 && temp.Store.Load() == persisted, "real window cancellation");
        NoticeIsland.Desktop.CloseAll();
        Wait(420);
        Check(!reopen.IsVisible && NoticeIsland.Desktop.Count == 0, "editor and notification closed");
        Console.WriteLine($"PASS  {_checks} live editor checks, using isolated files and recorded desktop writes.");
        return 0;
    }

    private static void ReviewWallpaper(ThemeKind theme)
    {
        var previousContext = SynchronizationContext.Current;
        try
        {
            int saves = 0, closes = 0;
            var system = theme == ThemeKind.Dark ? WindowsMode.Dark : WindowsMode.Light;
            var state = new WallpaperState(_photos, system, null);
            WallpaperSettings last = null;
            var panel = new WallpaperPanel(state, _photos, edit =>
            {
                saves++;
                last = edit;
                return Task.FromResult(new WallpaperState(edit, system, null));
            }, () => _photos.Light.Path);
            panel.Finished += result => closes++;
            Complete(panel.Loading);

            void Render(string kind, int width = 704, bool scales = false)
            {
                // 两轮布局允许自适应卡片完成换行和重新测量。
                Layout(panel, width);
                Pump();
                Layout(panel, width);
                Check(Find<Icon>(panel).All(icon =>
                    icon.FindResource("Icon." + icon.Kind) != null), "wallpaper glyphs");
                Check(panel.Light.Bounds.Width >= 216 && panel.Dark.Bounds.Height > 240 &&
                      panel.Apply.Bounds.Height == 42 && panel.Fit.Bounds.Height == 42, "wallpaper geometry " + kind);
                int h = (int)Math.Ceiling(panel.Bounds.Height);
                foreach (var scale in scales ? Scales : new[] { 1.5 })
                    Save(panel, scale, $"{theme}-wallpaper{kind}-{scale * 100}");
            }

            Render("", scales: true);
            Check(panel.Apply.Classes.Contains("primary") && panel.Rule.Classes.Contains("yoling"), "design library styles");
            Check(panel.Light.Thumbnail.Width > 0 && panel.Dark.Thumbnail.Height > 0 &&
                  panel.Light.Thumbnail.Image.PixelSize.Width <= 800 && panel.Dark.Thumbnail.Image.PixelSize.Height <= 800, "two decoded thumbnails");
            Check(panel.Draft == _photos && panel.Apply.IsEnabled, "initial wallpaper form");
            Check(panel.Dark.Selected.IsVisible == (system == WindowsMode.Dark),
                "active mode badge");
            panel.SetSystem(WindowsMode.Light);
            Check(panel.Light.Selected.IsVisible &&
                  panel.Dark.Selected.IsVisible == false && panel.Draft == _photos, "live system mode keeps edit");
            Check(AutomationProperties.GetName(panel.Dark.Choose) == "选择深色壁纸", "accessible slot names");
            panel.Fit.SelectedIndex = 2;
            Check(panel.Draft.Layout == WallpaperLayout.Fit &&
                  ((ImageBrush)panel.Light.Picture.Background).Stretch == Stretch.Uniform, "fit preview");
            panel.Rule.SelectedIndex = 2;
            Check(panel.Draft.Rule == WallpaperRule.Dark && panel.Dark.Selected.Text == "固定使用", "pin dark");
            Render("-fixed");
            Render("-narrow", 424);
            Check(Grid.GetRow(panel.Dark) == 1 && panel.SwapText.IsVisible == false &&
                panel.Dark.TranslatePoint(new Point(), panel)?.Y >= panel.Light.Bounds.Height, "stack narrow cards");
            Render("-restored");
            Check(Grid.GetRow(panel.Dark) == 0 && Grid.GetColumn(panel.Dark) == 1, "re-expand preview cards");
            Click(panel.Swap);
            Complete(panel.Loading);
            Check(panel.Light.Choice == _photos.Dark && panel.Dark.Choice == _photos.Light, "swap slots");
            Click(panel.Restore);
            Complete(panel.Loading);
            Check(panel.Light.Choice == _photos.Light && panel.Dark.Choice == _photos.Dark &&
                  panel.Draft.Layout == WallpaperLayout.Fit, "restore only the pair");
            Click(panel.Light.Remove);
            Check(panel.Light.Choice == null && panel.Apply.IsEnabled, "manual dark needs one file");
            panel.Rule.SelectedIndex = 0;
            Check(!panel.Apply.IsEnabled && panel.Hint.Text.Contains("两张"), "incomplete automatic pair blocked");
            Render("-incomplete");
            panel.Rule.SelectedIndex = 3;
            Check(panel.Apply.IsEnabled && !panel.Fit.IsEnabled && panel.Draft.Rule == WallpaperRule.Paused,
                "pause even with one slot missing");
            Click(panel.Light.FromDesktop);
            Until(() => !panel.Light.IsBusy, "current wallpaper chosen");
            Check(panel.Light.Choice == _photos.Light, "use current desktop as a slot");
            Render("-paused");
            Complete(panel.Dark.LoadAsync(WallpaperImage.FromFile(Path.Combine(_folder, "missing.jpg"))));
            Check(panel.Dark.Choice == _photos.Dark && panel.Feedback.IsVisible,
                "invalid file retains selection");
            panel.Rule.SelectedIndex = 1;
            Check(panel.Draft.Rule == WallpaperRule.Light && panel.Fit.IsEnabled, "fixed light");
            Check(saves == 0 && closes == 0, "all editing is non-destructive");
            Click(panel.Apply);
            Check(saves == 1 && closes == 1 && last == panel.Draft, "save applies once");
            Click(panel.Cancel);
            Check(saves == 1 && closes == 2, "cancel never commits");
            var empty = new WallpaperPanel(new(WallpaperSettings.Empty, null, null), null,
                _ => throw new IOException(), () => null);
            Complete(empty.Loading);
            Layout(empty, 704);
            Check(empty.Restore.IsVisible == false && !empty.Swap.IsEnabled &&
                  empty.Light.Thumbnail == null && empty.Dark.Thumbnail == null, "fresh machine starts paused");
            Check(!empty.Fit.IsEnabled && empty.Draft == WallpaperSettings.Empty, "no accidental installation defaults");
            empty.Rule.SelectedIndex = 0;
            Check(!empty.Apply.IsEnabled && empty.SystemLabel.Text.Contains("未知"), "unknown mode with no wallpaper");
            var first = empty.Light.LoadAsync(_photos.Light);
            Complete(empty.Light.LoadAsync(null));
            Complete(first);
            Check(empty.Light.Choice == null && !empty.Light.IsBusy, "stale preview cannot override clear");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
    }
}
