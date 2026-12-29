using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BthBuddy;

internal sealed record UpdateRelease(Version Version, long Size, string Sha256)
{
    internal static string Package(Version v) => $"DeviceBuddy-{v}-win-x64-portable.zip";
    internal static string Url(Version v) => $"https://github.com/ctxQ/DeviceBuddy/releases/download/v{v}/{Package(v)}";
}

// 版本信息仅来自本仓库。下载地址由版本号构造，归档内也不接受任何外部路径。
internal sealed class GitHubUpdates : IDisposable
{
    internal const string Latest = "https://api.github.com/repos/ctxQ/DeviceBuddy/releases/latest";
    internal static readonly Version Current = Version.Parse(typeof(Program).Assembly.GetName().Version.ToString(3));
    private const int MaxPackage = 200 * 1024 * 1024;
    private const int MaxExecutable = 300 * 1024 * 1024;
    private readonly HttpClient _client;

    internal GitHubUpdates(HttpMessageHandler handler = null)
    {
        _client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            MaxResponseContentBufferSize = 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(45)
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("DeviceBuddy/" + Current);
    }

    internal async Task<UpdateRelease> CheckAsync(Version installed, CancellationToken token)
    {
        using var response = await _client.GetAsync(Latest, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var release = doc.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException();
        var tag = release.GetProperty("tag_name").GetString();
        if (tag?.StartsWith('v') != true || !Version.TryParse(tag.AsSpan(1), out var v) ||
            v.Build < 0 || v.Revision >= 0 || tag != "v" + v) throw new InvalidDataException();
        if (v <= installed) return null;

        var item = release.GetProperty("assets").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == UpdateRelease.Package(v));
        long size = item.GetProperty("size").GetInt64();
        var digest = item.GetProperty("digest").GetString();
        if (item.GetProperty("state").GetString() != "uploaded" ||
            item.GetProperty("browser_download_url").GetString() != UpdateRelease.Url(v) ||
            size is <= 0 or > MaxPackage || digest?.Length != 71 ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(Uri.IsHexDigit))
            throw new InvalidDataException();
        return new UpdateRelease(v, size, digest[7..]);
    }

    private async Task<HttpResponseMessage> OpenAsync(Version version, CancellationToken token)
    {
        var url = new Uri(UpdateRelease.Url(version));
        for (int hop = 0; hop < 5; hop++)
        {
            var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is < 300 or >= 400)
                    throw new HttpRequestException("Unexpected download status", null, response.StatusCode);
                var next = response.Headers.Location;
                if (next == null || !next.IsAbsoluteUri || next.Scheme != "https" || !next.IsDefaultPort ||
                    next.UserInfo.Length > 0 || next.Host is not ("release-assets.githubusercontent.com" or
                        "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                    throw new InvalidDataException();
                url = next;
            }
        }
        throw new InvalidDataException();
    }

    internal async Task<string> DownloadAsync(UpdateRelease release, string destination, IProgress<int> progress,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var ct = timeout.Token;
        using var response = await OpenAsync(release.Version, ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long size && size != release.Size)
            throw new InvalidDataException();
        using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var zip = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        var hash = await CopyAsync(input, zip, release.Size, progress, ct).ConfigureAwait(false);
        if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        var exe = archive.Entries.Single(e => e.FullName == "设备助手.exe");
        if (exe.Length is <= 0 or > MaxExecutable) throw new InvalidDataException();
        using var data = exe.Open();
        await using (var stage = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            hash = await CopyAsync(data, stage, exe.Length, null, ct).ConfigureAwait(false);
        VerifyFile(destination, release.Version);
        return hash;
    }

    internal static void VerifyFile(string path, Version expected)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        if (info.ProductName != "设备助手 DeviceBuddy" || info.ProductVersion != expected.ToString() ||
            info.FileVersion != expected + ".0") throw new InvalidDataException();
    }

    private static async Task<string> CopyAsync(Stream input, Stream output, long size,
        IProgress<int> progress, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read, last = -1;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            int percent = (int)(total * 100 / size);
            if (last != percent) progress?.Report(last = percent);
        }
        if (total != size) throw new InvalidDataException();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public void Dispose() => _client.Dispose();
}
