using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using BthBuddy;

internal static partial class Checks
{
    private sealed class Response(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request.RequestUri));
        }
    }

    private static int CheckUpdatePackage(string zip)
    {
        using var temp = new TemporaryWallpapers();
        var file = new FileInfo(zip);
        var version = GitHubUpdates.Current;
        Check(file.Name == UpdateRelease.Package(version), "published package name");
        string digest = File.ReadLines(Path.Combine(file.DirectoryName, "SHA256SUMS.txt"))
            .Single(line => line.EndsWith("  " + file.Name, StringComparison.Ordinal))[..64];
        var release = new UpdateRelease(version, file.Length, digest);
        using var github = new GitHubUpdates(new Response(uri =>
        {
            Check(uri.AbsoluteUri == UpdateRelease.Url(version), "release address");
            return new() { Content = new StreamContent(file.OpenRead()) };
        }));
        string staged = temp.FileName("设备助手.exe.tmp");
        string hash = github.DownloadAsync(release, staged, null, default).GetAwaiter().GetResult();
        Check(hash == UpdateInstaller.Hash(Path.Combine(file.DirectoryName, "portable", "设备助手.exe")) &&
            hash == UpdateInstaller.Hash(staged), "updater stages the original executable byte-for-byte");
        Console.WriteLine($"PASS  DeviceBuddy updater verified v{version} ZIP and executable SHA-256 {hash}");
        return 0;
    }

    private static int CheckRelease()
    {
        using var github = new GitHubUpdates();
        var release = github.CheckAsync(new Version(0, 0, 0), default).GetAwaiter().GetResult();
        Console.WriteLine($"GitHub stable v{release.Version}, {release.Size} bytes, SHA-256 {release.Sha256}");
        Console.WriteLine($"App v{GitHubUpdates.Current}, update available: {release.Version > GitHubUpdates.Current}");
        return 0;
    }

    private static void VerifyUpdates()
    {
        using var temp = new TemporaryWallpapers();
        var version = GitHubUpdates.Current;
        var package = new MemoryStream();
        using (var zip = new ZipArchive(package, ZipArchiveMode.Create, true))
        {
            zip.CreateEntryFromFile(typeof(BthBuddy.Program).Assembly.Location, "设备助手.exe");
            zip.CreateEntry("../ignored");
        }
        var bytes = package.ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        string metadata = JsonSerializer.Serialize(new
        {
            tag_name = "v" + version, draft = false, prerelease = false,
            assets = new[] { new { name = UpdateRelease.Package(version), size = bytes.Length,
                browser_download_url = UpdateRelease.Url(version), state = "uploaded", digest = "sha256:" + digest } }
        });
        var json = metadata;
        int downloads = 0;
        string redirect = null;
        using var github = new GitHubUpdates(new Response(uri =>
        {
            if (uri.AbsoluteUri == GitHubUpdates.Latest) return new() { Content = new StringContent(json) };
            Check(uri.AbsoluteUri == UpdateRelease.Url(version), "downloads stay on GitHub");
            downloads++;
            if (redirect != null)
                return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(redirect) } };
            return new() { Content = new ByteArrayContent(bytes) };
        }));
        UpdateRelease Latest(Version current) => github.CheckAsync(current, default).GetAwaiter().GetResult();
        static void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { Check(true, name); return; }
            throw new InvalidOperationException(name);
        }

        var old = new Version(3, 1, 0);
        var release = Latest(old);
        Check(release.Version == version && release.Sha256 == digest && downloads == 0, "check without downloading");
        Check(Latest(version) == null && Latest(new Version(30, 0, 0)) == null, "same and older ignored");
        foreach (var invalid in new[]
        {
            metadata.Replace("false", "true"), metadata.Replace("v" + version, "v" + version + "-beta"),
            metadata.Replace("github.com", "example.invalid"), metadata.Replace("sha256:", "md5:"),
            metadata.Replace("uploaded", "new")
        })
        {
            json = invalid;
            Reject<InvalidDataException>(() => Latest(old), "reject malformed or non-stable release");
        }
        json = metadata;
        var path = temp.FileName("staged");
        string Download(UpdateRelease item, CancellationToken ct = default) =>
            github.DownloadAsync(item, path, null, ct).GetAwaiter().GetResult();
        Reject<OperationCanceledException>(() => Download(release, new CancellationToken(true)), "cancel before transfer");
        foreach (var url in new[] { "https://github.com.example.invalid/a", "http://release-assets.githubusercontent.com/a" })
        {
            redirect = url;
            Reject<InvalidDataException>(() => Download(release), "reject redirect");
        }
        redirect = null;
        Reject<InvalidDataException>(() => Download(release with { Size = release.Size + 1 }), "length mismatch");
        Reject<InvalidDataException>(() => Download(release with { Sha256 = new string('0', 64) }), "bad digest");
        Check(!File.Exists(path), "invalid download cannot stage a program");
        Check(Download(release) == UpdateInstaller.Hash(path), "verified root executable only");
        Reject<InvalidDataException>(() => GitHubUpdates.VerifyFile(path, old), "wrong product version");

        var target = temp.FileName("target");
        File.WriteAllText(target, "previous executable");
        var before = UpdateInstaller.Hash(target);
        var after = UpdateInstaller.Hash(path);
        Reject<InvalidDataException>(() => UpdateInstaller.ReplaceAndTest(target, path, before, "tampered", () => true),
            "reject changes after verification");
        Reject<IOException>(() => UpdateInstaller.ReplaceAndTest(target, path, before, after, () => false),
            "unconfirmed startup");
        Check(UpdateInstaller.Hash(target) == before && UpdateInstaller.Hash(path) == after, "atomic rollback");
        UpdateInstaller.ReplaceAndTest(target, path, before, after, () => UpdateInstaller.Hash(target) == after);
        Check(UpdateInstaller.Hash(target) == after && !File.Exists(path + ".previous"), "successful swap and cleanup");

        using var ui = new UpdateService(new GitHubUpdates(new Response(_ => new()
        {
            Content = new StringContent(metadata.Replace(version.ToString(), "30.1.0"))
        })));
        var settings = new Settings { FirstRun = false };
        var window = new PreferencesWindow(settings, _ => throw new Exception(), updates: ui);
        window.Show();
        Pump();
        Click(window.Updates);
        Wait(100);
        Check(window.Updates.Content is "一键更新" && ui.Available?.Version == new Version(30, 1, 0),
            "manual check offers one click install");
        window.NotifyUsb.IsChecked = !settings.NotifyUsb;
        Click(window.Updates);
        Check(window.UpdateStatus.Text.Contains("保存偏好"), "preserve unsaved preferences");
        window.Close();
    }
}
