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
    internal static string MirrorUrl(Version v) => "https://gh-proxy.org/" + Url(v);
}

internal readonly record struct UpdateProgress(bool Mirror, int Percent);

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

    private async Task<HttpResponseMessage> OpenAsync(Version version, CancellationToken token,
        long start, long end, bool partial, bool mirror)
    {
        try
        {
            return await OpenOnceAsync(version, token, start, end, partial, mirror).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == null && !token.IsCancellationRequested)
        {
            // A transient disconnect before headers arrived. Never retry a rejected redirect.
            await Task.Delay(650, token).ConfigureAwait(false);
            return await OpenOnceAsync(version, token, start, end, partial, mirror).ConfigureAwait(false);
        }
    }

    private async Task<HttpResponseMessage> OpenOnceAsync(Version version, CancellationToken token,
        long start, long end, bool partial, bool mirror)
    {
        var url = new Uri(mirror ? UpdateRelease.MirrorUrl(version) : UpdateRelease.Url(version));
        using var headers = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (mirror) headers.CancelAfter(TimeSpan.FromSeconds(18));
        for (int hop = 0; hop < 5; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,url);
            if (partial) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start,end);
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headers.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK ||
                (partial && response.StatusCode == HttpStatusCode.PartialContent)) return response;
            using (response)
            {
                // Never follow a mirror-provided URL. The fallback starts at the official release.
                if (mirror || (int)response.StatusCode is < 300 or >= 400)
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

    // One temporary file, bounded parallelism and one final digest check. Servers
    // that ignore Range can send the whole response on the first request.
    private async Task FetchPackage(UpdateRelease release, FileStream zip, IProgress<UpdateProgress> progress,
        CancellationToken token, bool mirror)
    {
        if (release.Size is <=0 or >MaxPackage) throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        progress?.Report(new(mirror, 0));
        int parts = release.Size >= 16 * 1024 * 1024 ? 4 : 1;
        long part = release.Size / parts;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var first = await OpenAsync(release.Version,stop.Token,0,part-1,parts>1,mirror).ConfigureAwait(false);
        if (first.StatusCode == HttpStatusCode.OK) parts=1;
        long received=0;
        int last=0;
        var gate = new object();
        var handle = zip.SafeFileHandle;

        async Task Transfer(int i)
        {
            long offset = i*part, limit = i==parts-1 ? release.Size : offset+part;
            var buffer = new byte[81920];
            async Task ReadPart(HttpResponseMessage response)
            {
                var headers = response.Content.Headers;
                if (headers.ContentLength is long length && length != limit-offset) throw new InvalidDataException();
                if (parts>1)
                {
                    var range=headers.ContentRange;
                    if (response.StatusCode!=HttpStatusCode.PartialContent || range?.Unit!="bytes" ||
                        range.From!=offset || range.To!=limit-1 || range.Length!=release.Size) throw new InvalidDataException();
                }
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                var idle=TimeSpan.FromSeconds(mirror ? 25 : 90);
                timeout.CancelAfter(idle);
                var ct=timeout.Token;
                using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                while (true)
                {
                    int read;
                    try { read=await input.ReadAsync(buffer,ct).ConfigureAwait(false); }
                    catch (IOException ex) { throw new HttpRequestException("Transfer interrupted",ex); }
                    if (read == 0) break;
                    if (read > limit-offset) throw new InvalidDataException();
                    await RandomAccess.WriteAsync(handle,buffer.AsMemory(0,read),offset,stop.Token).ConfigureAwait(false);
                    offset+=read;
                    timeout.CancelAfter(idle);
                    lock(gate)
                    {
                        received+=read;
                        int percent=(int)(received*100/release.Size);
                        if (percent!=last) progress?.Report(new(mirror, last=percent));
                    }
                }
                if (offset!=limit) throw new InvalidDataException();
            }
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    using var response = i==0 && attempt==0 ? first :
                        await OpenAsync(release.Version,stop.Token,offset,limit-1,true,mirror).ConfigureAwait(false);
                    try
                    {
                        await ReadPart(response).ConfigureAwait(false);
                        return;
                    }
                    catch (Exception ex) when (parts > 1 && attempt < 2 && offset < limit &&
                        !stop.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or HttpIOException)
                    {
                        // Resume only on this origin, from the first byte not written to disk.
                        await Task.Delay(500 * (attempt + 1),stop.Token).ConfigureAwait(false);
                    }
                }
            }
            catch { stop.Cancel(); throw; }
        }
        await Task.WhenAll(Enumerable.Range(0,parts).Select(Transfer)).ConfigureAwait(false);
        if (received!=release.Size || zip.Length!=release.Size) throw new InvalidDataException();
    }

    internal async Task<string> DownloadAsync(UpdateRelease release, string destination, IProgress<UpdateProgress> progress,
        CancellationToken token, bool preferMirror = false)
    {
        using var zip = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        async Task FetchVerified(bool mirror)
        {
            await FetchPackage(release, zip, progress, token, mirror).ConfigureAwait(false);
            zip.Position = 0;
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(zip, token).ConfigureAwait(false));
            if (!digest.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        }
        try { await FetchVerified(preferMirror).ConfigureAwait(false); }
        catch (Exception ex) when (preferMirror && !token.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or InvalidDataException or HttpIOException)
        {
            // All previous range requests have finished. Discard all mirror bytes
            // before one independent attempt using the same official metadata.
            token.ThrowIfCancellationRequested();
            zip.SetLength(0);
            zip.Position = 0;
            await FetchVerified(false).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        var exe = archive.Entries.Single(e => e.FullName == "设备助手.exe");
        if (exe.Length is <= 0 or > MaxExecutable) throw new InvalidDataException();
        using var data = exe.Open();
        string hash;
        await using (var stage = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            hash = await CopyAsync(data, stage, exe.Length, token).ConfigureAwait(false);
        VerifyFile(destination, release.Version);
        return hash;
    }

    internal static void VerifyFile(string path, Version expected)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        if (info.ProductName != "设备助手 DeviceBuddy" || info.ProductVersion != expected.ToString() ||
            info.FileVersion != expected + ".0") throw new InvalidDataException();
    }

    private static async Task<string> CopyAsync(Stream input, Stream output, long size, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        if (total != size) throw new InvalidDataException();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public void Dispose() => _client.Dispose();
}
