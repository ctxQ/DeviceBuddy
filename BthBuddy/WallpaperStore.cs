using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace BthBuddy;

internal enum WindowsMode { Light, Dark }
internal enum WallpaperRule { Paused, FollowSystem, Light, Dark }

// 除原样保留外，与 DESKTOP_WALLPAPER_POSITION 一一对应。
internal enum WallpaperLayout { Keep = -1, Center, Tile, Stretch, Fit, Fill, Span }

internal sealed record WallpaperImage(string Path, string Name)
{
    internal static WallpaperImage FromFile(string path) =>
        new(System.IO.Path.GetFullPath(path), System.IO.Path.GetFileName(path));
}

internal sealed record WallpaperSettings(WallpaperRule Rule, WallpaperLayout Layout,
                                          WallpaperImage Light, WallpaperImage Dark)
{
    internal static WallpaperSettings Empty => new(WallpaperRule.Paused, WallpaperLayout.Keep, null, null);

    internal WindowsMode? Target(WindowsMode? system) => Rule switch
    {
        WallpaperRule.FollowSystem => system,
        WallpaperRule.Light => WindowsMode.Light,
        WallpaperRule.Dark => WindowsMode.Dark,
        _ => null
    };

    internal WallpaperImage For(WindowsMode mode) => mode == WindowsMode.Light ? Light : Dark;

    internal string ValidationError()
    {
        if (!Enum.IsDefined(Rule) || !Enum.IsDefined(Layout)) return "壁纸选项无效，请重新选择。";
        if (Rule == WallpaperRule.FollowSystem && (Light == null || Dark == null))
            return "跟随系统需要浅色和深色两张壁纸。";
        if (Rule == WallpaperRule.Light && Light == null) return "请先选择浅色壁纸。";
        if (Rule == WallpaperRule.Dark && Dark == null) return "请先选择深色壁纸。";
        return null;
    }

    internal string RuleText => Rule switch
    {
        WallpaperRule.FollowSystem => "跟随系统",
        WallpaperRule.Light => "固定浅色",
        WallpaperRule.Dark => "固定深色",
        _ => "已暂停"
    };
}

internal sealed record WallpaperPreview(Bitmap Image, int Width, int Height) : IDisposable
{
    public void Dispose() => Image.Dispose();
    internal const string Formats = "*.jpg;*.jpeg;*.png;*.bmp";

    internal static bool Supports(string path) =>
        Path.GetExtension(path)?.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp";

    // 文件只在读取期间打开。读取缩略图、验证内容和复制文件均在后台执行。
    internal static WallpaperPreview Read(string path)
    {
        if (!Supports(path)) throw new InvalidDataException("请选择 JPG、PNG 或 BMP 图片。");
        if (!File.Exists(path)) throw new FileNotFoundException("找不到图片，请重新选择。");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 134217728)
            throw new InvalidDataException("请选择不超过 128 MB 的有效图片。");
        try
        {
            // 先核对格式和像素上限，再按最长边解码。释放解码器后仍由调用方持有文件流。
            int w, h;
            using (var codec = SKCodec.Create(new SKManagedStream(stream, false)))
            {
                if (codec == null) throw new InvalidDataException("无法读取图片，请重新选择。");
                var format = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".png" => SKEncodedImageFormat.Png,
                    ".bmp" => SKEncodedImageFormat.Bmp,
                    _ => SKEncodedImageFormat.Jpeg
                };
                if (codec.EncodedFormat != format) throw new InvalidDataException("图片内容与文件扩展名不一致。");
                w = codec.Info.Width;
                h = codec.Info.Height;
            }
            if (w <= 0 || h <= 0 || (long)w * h > 100000000)
                throw new InvalidDataException("这张图片的分辨率超出范围，请选择一亿像素以内的图片。");
            stream.Position = 0;
            var image = Math.Max(w, h) <= 800 ? new Bitmap(stream) :
                w >= h ? Bitmap.DecodeToWidth(stream, 800) : Bitmap.DecodeToHeight(stream, 800);
            if (image == null) throw new InvalidDataException("图片无法解码，请重新选择。");
            return new(image, w, h);
        }
        catch (Exception ex) when (ex is not InvalidDataException and not OutOfMemoryException)
        {
            throw new InvalidDataException("图片无法解码，请换一张有效的 JPG、PNG 或 BMP 图片。", ex);
        }
    }
}

/// <summary>壁纸和设备偏好分开保存。配置只记录应用图片目录内的文件名，原图不被改动。</summary>
internal sealed class WallpaperStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BthBuddy", "Wallpapers");
    internal string Folder { get; }
    internal string Pictures => Path.Combine(Folder, "Images");
    internal string Config => Path.Combine(Folder, "settings.json");

    internal WallpaperStore(string folder) => Folder = Path.GetFullPath(folder);

    internal WallpaperSettings SnowPeak()
    {
        string light = Path.Combine(Pictures, "Light.png");
        string dark = Path.Combine(Pictures, "Dark.jpg");
        return File.Exists(light) && File.Exists(dark)
            ? new(WallpaperRule.FollowSystem, WallpaperLayout.Keep,
                  WallpaperImage.FromFile(light), WallpaperImage.FromFile(dark))
            : null;
    }

    internal WallpaperSettings Load()
    {
        if (!File.Exists(Config)) return WallpaperSettings.Empty;
        var saved = JsonSerializer.Deserialize<WallpaperSettings>(File.ReadAllText(Config), Json)
            ?? throw new InvalidDataException("壁纸配置为空。");
        var error = saved.ValidationError();
        if (error != null) throw new InvalidDataException(error);
        return saved with { Light = Expand(saved.Light), Dark = Expand(saved.Dark) };
    }

    private WallpaperImage Expand(WallpaperImage saved)
    {
        if (saved == null) return null;
        if (string.IsNullOrWhiteSpace(saved.Path) || !KnownFile(saved.Path) ||
            string.IsNullOrWhiteSpace(saved.Name) || saved.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("壁纸配置中的文件名无效。");
        return saved with { Path = Path.Combine(Pictures, saved.Path) };
    }

    private static bool IsImport(string file) =>
        Path.GetFileName(file) == file && WallpaperPreview.Supports(file) &&
        Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _);

    private static bool KnownFile(string file) => file is "Light.png" or "Dark.jpg" || IsImport(file);
    private static WallpaperImage Relative(WallpaperImage image) =>
        image == null ? null : image with { Path = Path.GetFileName(image.Path) };

    internal static bool Same(string a, string b) =>
        !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // 只有按下保存才导入。先校验复制后的数据，再原子替换配置，失败则撤销本次新增的副本。
    internal WallpaperSettings Save(WallpaperSettings edit)
    {
        string error = edit.ValidationError();
        if (error != null) throw new InvalidDataException(error);
        Directory.CreateDirectory(Pictures);
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tmp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");

        WallpaperImage Import(WallpaperImage source, WindowsMode slot)
        {
            if (source == null) return null;
            var path = Path.GetFullPath(source.Path);
            bool owned = Same(Path.GetDirectoryName(path), Pictures) && KnownFile(Path.GetFileName(path));
            if (owned)
            {
                // 已丢失的非活动槽不应阻塞暂停、固定另一张图片或修复设置。
                if (edit.Rule == WallpaperRule.FollowSystem || edit.Target(null) == slot)
                    WallpaperPreview.Read(path).Dispose();
                return source;
            }
            if (!WallpaperPreview.Supports(path)) throw new InvalidDataException("请选择 JPG、PNG 或 BMP 图片。");
            if (!copies.TryGetValue(path, out string local))
            {
                var info = new FileInfo(path);
                if (!info.Exists) throw new FileNotFoundException("找不到所选图片，请重新选择。");
                if (info.Length > 134217728) throw new InvalidDataException("请选择不超过 128 MB 的图片。");
                local = Path.Combine(Pictures, Guid.NewGuid().ToString("N") + Path.GetExtension(path).ToLowerInvariant());
                using (var output = new FileStream(local, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    copies.Add(path, local);
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    input.CopyTo(output);
                }
                WallpaperPreview.Read(local).Dispose();
            }
            return new(local, Path.GetFileName(path));
        }

        try
        {
            var saved = edit with { Light = Import(edit.Light, WindowsMode.Light), Dark = Import(edit.Dark, WindowsMode.Dark) };
            string json = JsonSerializer.Serialize(saved with
                { Light = Relative(saved.Light), Dark = Relative(saved.Dark) }, Json);
            File.WriteAllText(tmp, json);
            File.Move(tmp, Config, true);
            return saved;
        }
        catch
        {
            foreach (var path in copies.Values) TryDelete(path);
            TryDelete(tmp);
            throw;
        }
    }

    // 仅释放本应用上一次配置中已被替换的导入副本。保留当前桌面、雪山原图和外部源文件。
    internal void ReleaseReplaced(WallpaperSettings previous, WallpaperSettings next, string desktop)
    {
        if (string.IsNullOrWhiteSpace(desktop)) return;
        foreach (var image in new[] { previous.Light, previous.Dark })
        {
            var path = image?.Path;
            if (string.IsNullOrWhiteSpace(path) || !Same(Path.GetDirectoryName(path), Pictures) ||
                !IsImport(Path.GetFileName(path)) || Same(path, next.Light?.Path) || Same(path, next.Dark?.Path) ||
                Same(path, desktop)) continue;
            TryDelete(path);
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
