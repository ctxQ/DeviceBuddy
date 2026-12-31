using BthBuddy;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

internal static partial class Checks
{
    private sealed class RouteLog : IProgress<UpdateProgress>
    {
        internal readonly List<UpdateProgress> Events = new();
        public void Report(UpdateProgress value) => Events.Add(value);
    }

    private static void CheckMirrorFallback(string metadata, byte[] package, UpdateRelease official)
    {
        using var temp = new TemporaryWallpapers();
        var corrupt = (byte[])package.Clone();
        corrupt[0] ^= 1;
        var url = UpdateRelease.Url(official.Version);
        foreach (var mode in new[]{"mirror","direct","offline","timeout","redirect","corrupt","short","both-bad","cancel"})
        {
            using var cancel = new CancellationTokenSource();
            var calls = new List<string>();
            var route = new RouteLog();
            string target = temp.FileName(mode);
            using var updater = new GitHubUpdates(new Response(uri =>
            {
                calls.Add(uri.AbsoluteUri);
                if (uri.AbsoluteUri == GitHubUpdates.Latest)
                    return new() { Content = new StringContent(metadata) };
                if (uri.AbsoluteUri == url)
                    return new() { Content = new ByteArrayContent(mode=="both-bad" ? corrupt : package) };
                if (uri.AbsoluteUri != "https://gh-proxy.org/" + url)
                    throw new InvalidOperationException("Unexpected download host");
                if (mode == "cancel") { cancel.Cancel(); cancel.Token.ThrowIfCancellationRequested(); }
                return mode switch
                {
                    "offline" => new(HttpStatusCode.BadGateway),
                    "timeout" => throw new TaskCanceledException(),
                    "redirect" => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://example.invalid/") } },
                    "corrupt" or "both-bad" => new() { Content = new ByteArrayContent(corrupt) },
                    "short" => new() { Content = new ByteArrayContent(package, 0, package.Length-1) },
                    _ => new() { Content = new ByteArrayContent(package) }
                };
            }));
            var release = updater.CheckAsync(new Version(0,0,0),default).GetAwaiter().GetResult();
            Check(calls.SequenceEqual(new[]{GitHubUpdates.Latest}) && release==official, "official metadata only: "+mode);
            try
            {
                var hash=updater.DownloadAsync(release,target,route,cancel.Token,mode!="direct").GetAwaiter().GetResult();
                Check(mode is not ("both-bad" or "cancel") && hash==UpdateInstaller.Hash(typeof(BthBuddy.Program).Assembly.Location),
                    "verified download: "+mode);
                Check(route.Events.Last()==new UpdateProgress(mode=="mirror",100),"reported final route: "+mode);
            }
            catch(OperationCanceledException) when (mode=="cancel")
            {
                Check(!File.Exists(target) && !calls.Contains(url), "cancellation never triggers a retry");
            }
            catch(InvalidDataException) when (mode=="both-bad")
            {
                Check(!File.Exists(target), "two corrupt packages never reach staging");
            }
            var expected = new List<string>{GitHubUpdates.Latest};
            if (mode!="direct") expected.Add("https://gh-proxy.org/"+url);
            if (mode is not ("cancel" or "mirror")) expected.Add(url);
            Check(calls.SequenceEqual(expected),"no unnecessary requests or redirect hops: "+mode);
        }
    }

    private sealed class InterruptedBody(byte[] package, int start, int length) : MemoryStream(package,start,length,false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position > 0) throw new IOException("Simulated mid-stream disconnect");
            return base.ReadAsync(buffer[..4096],ct);
        }
    }

    private sealed class RangedPackage(byte[] package, string mode) : HttpMessageHandler
    {
        public int Count;
        public bool Resumed;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Count);
            if (mode=="single")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new ByteArrayContent(package)});
            var range=request.Headers.Range.Ranges.Single();
            int start=checked((int)range.From.Value), end=checked((int)range.To.Value);
            int len=end-start+1;
            if (start==4096 && mode=="resume") Resumed=true;
            HttpContent body=mode=="resume" && start==0
                ? new StreamContent(new InterruptedBody(package,start,len))
                : new ByteArrayContent(package,start,mode=="short" && start==0 ? len-1 : len);
            body.Headers.ContentRange=new ContentRangeHeaderValue(
                mode=="offset" && start>0?start-1:start,end,package.Length+(mode=="size"?1:0));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent){Content=body});
        }
    }

    private static void CheckRangeTransfers()
    {
        using var temp=new TemporaryWallpapers();
        using var source=new MemoryStream();
        using (var zip=new ZipArchive(source,ZipArchiveMode.Create,true))
        {
            zip.CreateEntryFromFile(typeof(BthBuddy.Program).Assembly.Location,"设备助手.exe");
            using var padding=zip.CreateEntry("padding",CompressionLevel.NoCompression).Open();
            byte[] block=new byte[1024*1024];
            for(int i=0;i<16;i++) padding.Write(block);
        }
        var bytes=source.ToArray();
        var release=new UpdateRelease(GitHubUpdates.Current,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes)));
        foreach (string mode in new[]{"ranges","single","resume","offset","size","short","bad-digest"})
        {
            var transport=new RangedPackage(bytes,mode);
            using var client=new GitHubUpdates(transport);
            string destination=temp.FileName(mode);
            var metadata=mode=="bad-digest"? release with {Sha256=new string('0',64)} : release;
            try
            {
                var log = new RouteLog();
                var result=client.DownloadAsync(metadata,destination,log,default,mode=="resume").GetAwaiter().GetResult();
                Check(mode is "single" or "ranges" or "resume" && transport.Count==(mode=="single"?1:mode=="resume"?5:4) &&
                    result==UpdateInstaller.Hash(typeof(BthBuddy.Program).Assembly.Location),
                    "large verified package, transport "+mode);
                if (mode=="resume")
                    Check(transport.Resumed && log.Events.All(e=>e.Mirror) &&
                        log.Events.Select(e=>e.Percent).SequenceEqual(log.Events.Select(e=>e.Percent).Distinct().Order()),
                        "resume starts at exact offset without resetting progress or changing host");
            }
            catch(InvalidDataException) when(mode is not ("single" or "ranges" or "resume"))
            {
                Check(!File.Exists(destination),"bad package rejected before extracting: "+mode);
            }
        }
    }

    // Exercise the regular staging and atomic rollback paths on copies only.
    private static void RehearseUpdate(TemporaryWallpapers temp,string oldProgram,string staged,string candidate)
    {
        var oldInfo=FileVersionInfo.GetVersionInfo(oldProgram);
        var version=Version.Parse(oldInfo.ProductVersion);
        GitHubUpdates.VerifyFile(oldProgram,version);
        Check(version<GitHubUpdates.Current,"rehearsal requires an older DeviceBuddy binary");
        string target=temp.FileName("设备助手.exe");
        File.Copy(oldProgram,target);
        string before=UpdateInstaller.Hash(target);
        bool failed=false;
        try {UpdateInstaller.ReplaceAndTest(target,staged,before,candidate,()=>false);}
        catch(IOException){ failed=true; }
        Check(failed && UpdateInstaller.Hash(target)==before && UpdateInstaller.Hash(staged)==candidate,
            "failed startup returned the exact old binary");
        Console.WriteLine($"PASS  simulated startup failure restored {version} byte-for-byte");
        UpdateInstaller.ReplaceAndTest(target,staged,before,candidate,()=>
        {
            GitHubUpdates.VerifyFile(target,GitHubUpdates.Current);
            using var child=Process.Start(new ProcessStartInfo(target,"--preview touchpad")
                { UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden });
            if (child==null) return false;
            try
            {
                var clock=Stopwatch.StartNew();
                while (!child.HasExited && clock.ElapsedMilliseconds<14000)
                {
                    Thread.Sleep(160);
                    child.Refresh();
                    if (child.MainWindowTitle!="触摸板预览 · 设备助手") continue;
                    Thread.Sleep(1600);
                    child.Refresh();
                    return child.Responding && child.CloseMainWindow() && child.WaitForExit(8000) && child.ExitCode==0;
                }
                return false;
            }
            finally {if(!child.HasExited)child.CloseMainWindow();}
        });
        Check(UpdateInstaller.Hash(target)==candidate && !File.Exists(staged+".previous") &&
            UpdateInstaller.Hash(oldProgram)==before,"rehearsal leaves original binary intact");
        Console.WriteLine($"PASS  isolated swap {version} -> {GitHubUpdates.Current}, startup and cleanup");
    }
}
