using BthBuddy;
using Microsoft.Win32;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;

internal static partial class Checks
{
    private sealed class TemporaryWallpapers : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("BthBuddy-Wallpaper-");
        internal WallpaperStore Store { get; }
        internal string FileName(string name) => Path.Combine(_directory.FullName, name);
        internal TemporaryWallpapers() => Store = new WallpaperStore(_directory.FullName);
        public void Dispose()
        {
            if (_directory.Parent?.FullName != new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd('\\') ||
                !_directory.Name.StartsWith("BthBuddy-Wallpaper-") || _directory.LinkTarget != null) return;
            foreach (var dir in _directory.EnumerateDirectories())
            {
                if (dir.FullName != Store.Pictures || dir.LinkTarget != null) continue;
                foreach (var file in dir.EnumerateFiles()) file.Delete();
                dir.Delete();
            }
            foreach (var file in _directory.EnumerateFiles()) file.Delete();
            _directory.Delete();
        }
    }

    private sealed class Colors : IWindowsColors
    {
        private readonly AutoResetEvent _event = new(false);
        internal volatile int Mode;
        internal int Arms;
        public WaitHandle Changed => _event;
        public bool Arm() { Interlocked.Increment(ref Arms); return true; }
        public WindowsMode? Read() => Mode < 0 ? null : (WindowsMode)Mode;
        internal void Signal(WindowsMode? mode)
        {
            Mode = mode == null ? -1 : (int)mode;
            _event.Set();
        }
        public void Dispose() => _event.Dispose();
    }

    private sealed class Desktop : IWallpaperDesktop
    {
        public readonly ConcurrentQueue<DesktopState> Writes = new();
        public DesktopState Read() => Writes.LastOrDefault() ?? new DesktopState(null, WallpaperLayout.Fill);
        public void Apply(string path, WallpaperLayout layout) => Writes.Enqueue(new(path, layout));
    }

    private static void VerifyWallpaperFiles()
    {
        using var temp = new TemporaryWallpapers();
        var store = temp.Store;
        Check(store.Load() == WallpaperSettings.Empty && store.SnowPeak() == null && !File.Exists(store.Config),
            "new install does not change wallpaper");
        var original = _photos.Dark.Path;
        var custom = temp.FileName("桌 面 雪山 = 自定义 ①" + Path.GetExtension(original));
        File.Copy(original, custom);
        var saved = store.Save(_photos with { Dark = WallpaperImage.FromFile(custom), Layout = WallpaperLayout.Span });
        Check(saved == store.Load() && File.Exists(saved.Light.Path) && File.Exists(saved.Dark.Path) &&
              Path.GetDirectoryName(saved.Dark.Path) == store.Pictures, "managed copies and config round trip");
        Check(!File.ReadAllText(store.Config).Contains(Path.GetDirectoryName(custom)) &&
              saved.Dark.Name == Path.GetFileName(custom), "portable relative names and Unicode metadata");
        File.Move(custom, custom + ".moved");
        Check(WallpaperPreview.Read(saved.Dark.Path).Height > 0, "original may be moved");
        var wrong = temp.FileName("invalid.png");
        File.WriteAllText(wrong, "invalid image");
        var prior = Directory.GetFiles(store.Pictures).Length;
        bool rejected = false;
        try { store.Save(_photos with { Dark = WallpaperImage.FromFile(wrong) }); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && saved == store.Load() && Directory.GetFiles(store.Pictures).Length == prior,
            "bad second image rolls back only the new copies");
        Check((saved with { Dark = null }).ValidationError() != null &&
              (saved with { Light = null, Rule = WallpaperRule.Dark }).ValidationError() == null,
            "only required slots are mandatory");
        var both = store.Save(_photos with { Light = _photos.Dark });
        Check(both.Light.Path == both.Dark.Path, "can use the same image in both modes");
        store.ReleaseReplaced(saved, both, saved.Dark.Path);
        Check(File.Exists(saved.Dark.Path) && !File.Exists(saved.Light.Path) && File.Exists(both.Light.Path),
            "replaced image cleanup protects active desktop");
        store.ReleaseReplaced(_photos, both, saved.Dark.Path);
        Check(File.Exists(original) && File.Exists(custom + ".moved"), "external sources are retained");
        File.WriteAllText(store.Config, File.ReadAllText(store.Config)
            .Replace(Path.GetFileName(both.Light.Path), "../external.jpg"));
        rejected = false;
        try { store.Load(); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "reject config references outside managed folder");
        File.WriteAllText(store.Config, "{");
        rejected = false;
        try { store.Load(); } catch (JsonException) { rejected = true; }
        Check(rejected, "invalid JSON is not applied");
        Check(WallpaperSettings.Empty.Target(WindowsMode.Dark) == null &&
              _photos.Target(null) == null &&
              _photos.Target(WindowsMode.Light) == WindowsMode.Light &&
              _photos.Target(WindowsMode.Dark) == WindowsMode.Dark, "color routing");
        Check((int)WallpaperLayout.Center == 0 && (int)WallpaperLayout.Fill == 4 &&
              (int)WallpaperLayout.Span == 5 && (int)WallpaperLayout.Keep == -1, "Windows layout values");
    }

    private static void VerifyWallpaperService()
    {
        using var temp = new TemporaryWallpapers();
        var store = temp.Store;
        var current = store.Save(_photos);
        var source = new Colors { Mode = (int)WindowsMode.Dark };
        var desktop = new Desktop();
        using var service = new WallpaperService(store, source, desktop, settleMs: 90);
        service.Start();
        service.Start();
        Until(() => desktop.Writes.Count == 1, "apply on startup once");
        Check(desktop.Read().Path == current.Dark.Path && desktop.Read().Layout == WallpaperLayout.Keep,
            "startup matches system mode");
        source.Signal(WindowsMode.Dark);
        Wait(200);
        Check(desktop.Writes.Count == 1, "unrelated personalization change ignored");
        source.Signal(WindowsMode.Light);
        Wait(25);
        source.Signal(WindowsMode.Dark);
        Wait(250);
        Check(desktop.Writes.Count == 1, "rapid transient color changes debounced");
        source.Signal(WindowsMode.Light);
        Until(() => desktop.Writes.Count == 2, "automatic switch to light");
        Check(desktop.Read().Path == current.Light.Path && source.Arms > 1, "registry subscription rearmed");
        var fixedDark = current with { Rule = WallpaperRule.Dark, Layout = WallpaperLayout.Fit };
        Complete(service.SaveAsync(fixedDark));
        Check(desktop.Writes.Count == 3 && desktop.Read() == new DesktopState(current.Dark.Path, WallpaperLayout.Fit),
            "manual fixed image and position");
        source.Signal(WindowsMode.Dark);
        Until(() => service.State.SystemMode == WindowsMode.Dark, "fixed mode still updates system indicator");
        Check(desktop.Writes.Count == 3, "fixed ignores theme change");
        Complete(service.SaveAsync(fixedDark with { Rule = WallpaperRule.Paused }));
        source.Signal(WindowsMode.Light);
        Until(() => service.State.SystemMode == WindowsMode.Light, "paused indicator updates");
        Check(desktop.Writes.Count == 3 && store.Load().Rule == WallpaperRule.Paused, "pause is persistent and non-writing");
        Complete(service.SaveAsync(current));
        Check(desktop.Writes.Count == 4 && desktop.Read().Path == current.Light.Path,
            "resume applies current color immediately");
        source.Signal(null);
        Until(() => service.State.Error != null, "unknown Windows mode warning");
        Check(desktop.Writes.Count == 4, "unknown mode preserves previous wallpaper");
        source.Signal(WindowsMode.Dark);
        Until(() => desktop.Writes.Count == 5 && service.State.Error == null, "recover and switch to dark");
        Check(desktop.Read().Path == current.Dark.Path, "dark path is correct");
        var invalid = service.SaveAsync(current with { Light = null });
        Until(() => invalid.IsCompleted, "invalid request answered");
        Check(invalid.Exception?.GetBaseException() is InvalidDataException && service.State.Settings == current &&
              desktop.Writes.Count == 5, "failed save leaves service and desktop unchanged");
        Complete(service.SaveAsync(current with { Rule = WallpaperRule.Light }));
        Check(desktop.Read().Path == current.Light.Path && desktop.Writes.Count == 6, "fixed light works after failure");
        service.Dispose();
        bool shutdown = false;
        try { service.SaveAsync(current); } catch (ObjectDisposedException) { shutdown = true; }
        Check(shutdown && desktop.Writes.Count == 6, "shutdown releases worker and rejects saves");
    }

    private static int ProbeWallpaper()
    {
        using var colors = new WindowsColors();
        Check(colors.Arm(), "Windows personalisation key subscription");
        var desktop = new WindowsWallpaper().Read();
        var store = new WallpaperStore(WallpaperStore.DefaultFolder);
        var preferences = store.Load();
        var mode = colors.Read();
        Check(mode != null, "Windows color available");
        Console.WriteLine($"Windows={mode}, layout={desktop.Layout}, desktop file present={File.Exists(desktop.Path)}.");
        Console.WriteLine($"Mode={preferences.Rule}, installed originals={store.SnowPeak() != null}.");
        if (preferences.Target(mode) is WindowsMode target)
        {
            Check(WallpaperStore.Same(desktop.Path, preferences.For(target).Path), "real desktop matches saved wallpaper");
            foreach (var image in new[] { preferences.Light, preferences.Dark }.Where(i => i != null))
            {
                var data = WallpaperPreview.Read(image.Path);
                Console.WriteLine($"Stored image: {data.Width} x {data.Height}.");
            }
        }
        Console.WriteLine($"PASS  {_checks} live read-only wallpaper checks.");
        return 0;
    }

    private static int VerifyRegistryNotifications()
    {
        var path = @"Software\DeviceBuddyChecks-" + Guid.NewGuid().ToString("N");
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(path);
            key.SetValue("SystemUsesLightTheme", 0);
            key.SetValue("AppsUseLightTheme", 1);
            using var watcher = new WindowsColors(path);
            Check(watcher.Arm() && watcher.Read() == WindowsMode.Dark, "mixed colors use system");
            key.SetValue("SystemUsesLightTheme", 1);
            Check(watcher.Changed.WaitOne(2000) && watcher.Read() == WindowsMode.Light, "real light notification");
            Check(watcher.Arm(), "rearm key");
            key.SetValue("SystemUsesLightTheme", 0);
            Check(watcher.Changed.WaitOne(2000) && watcher.Read() == WindowsMode.Dark, "real dark notification");
            using var scratch = new TemporaryWallpapers();
            var pair = scratch.Store.Save(WallpaperPhotos(null));
            var recorder = new Desktop();
            using var service = new WallpaperService(scratch.Store, new WindowsColors(path), recorder);
            service.Start();
            Until(() => recorder.Writes.Count == 1, "initial registry state applied");
            Check(recorder.Read().Path == pair.Dark.Path, "registry routes dark image");
            key.SetValue("AppsUseLightTheme", 0);
            Wait(700);
            Check(recorder.Writes.Count == 1, "app-only color notification ignored");
            key.SetValue("SystemUsesLightTheme", 1);
            Until(() => recorder.Writes.Count == 2, "registry signal drives automatic wallpaper");
            Check(recorder.Read().Path == pair.Light.Path, "registry routes light image");
            key.SetValue("SystemUsesLightTheme", 0);
            Until(() => recorder.Writes.Count == 3, "second registry signal drives automatic wallpaper");
            Check(recorder.Read().Path == pair.Dark.Path, "rearmed notification routes dark image");
            Console.WriteLine($"PASS  {_checks} isolated registry tests. Personalize key untouched.");
            return 0;
        }
        finally { Registry.CurrentUser.DeleteSubKey(path, false); }
    }
}
