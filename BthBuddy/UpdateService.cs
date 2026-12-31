using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace BthBuddy;

internal sealed class UpdateService : IDisposable
{
    private readonly GitHubUpdates _github;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(45) };
    private CancellationTokenSource _operation;
    private bool _disposed;
    private bool _background;

    internal event Action Changed;
    internal event Action<Version> Found;
    internal UpdateRelease Available { get; private set; }
    internal bool Busy => _operation != null;
    internal bool Installing { get; private set; }
    internal bool Restarting { get; private set; }
    internal string Status { get; private set; } = "仅在你点击更新后下载，保留设置和壁纸。";
    internal string ActionText => Restarting ? "准备重启…" : Busy ? "取消" : Available != null ? "一键更新" : "检查更新";

    internal UpdateService(GitHubUpdates github = null)
    {
        _github = github ?? new GitHubUpdates();
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromDays(1);
            await RunAsync(true);
        };
    }

    internal void Schedule(bool enabled)
    {
        if (enabled && !_timer.IsEnabled)
        {
            _timer.Interval = TimeSpan.FromSeconds(45);
            _timer.Start();
        }
        else if (!enabled)
        {
            _timer.Stop();
            if (_background) Cancel();
        }
    }

    internal void Cancel()
    {
        if (!Restarting) _operation?.Cancel();
    }

    private void Show(string text)
    {
        Status = text;
        if (!_disposed) Changed?.Invoke();
    }

    // 单文件发布的程序集没有磁盘路径。调试构建依赖同目录 DLL，不能仅覆盖 apphost。
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile", "IL3000",
        Justification = "An empty Location is the single-file deployment check.")]
    private static bool SingleFile => string.IsNullOrEmpty(typeof(Program).Assembly.Location);

    internal async Task RunAsync(bool background, Func<string> blocked = null, bool preferMirror = false)
    {
        if (_disposed || Busy) return;
        _background = background;
        using var operation = _operation = new CancellationTokenSource();
        var token = operation.Token;
        string staged = null;
        try
        {
            // 定时器即使在已有新版时也只能检查，安装必须由用户主动请求。
            if (background || Available == null)
            {
                Show("正在连接 GitHub…");
                var next = await _github.CheckAsync(GitHubUpdates.Current, token);
                token.ThrowIfCancellationRequested();
                bool notify = next != null && next.Version != Available?.Version;
                Available = next;
                Show(next == null ? "已是最新版本。" :
                    $"发现 {next.Version}  ·  {next.Size / 1048576d:0.#} MB，更新后自动重启，保留设置和壁纸。");
                if (notify) Found?.Invoke(next.Version);
                return;
            }

            if (blocked?.Invoke() is string reason) { Show(reason); return; }
            if (!SingleFile)
            {
                Show("请使用发布版更新，或前往 GitHub 下载。");
                return;
            }
            Installing = true;
            var id = Guid.NewGuid();
            staged = UpdateInstaller.Stage(Startup.ExePath, id);
            Show($"正在下载 {Available.Version}…");
            var progress = new Progress<UpdateProgress>(p =>
            {
                if (_operation != operation || Restarting || token.IsCancellationRequested) return;
                string source = p.Mirror ? "GH-Proxy" : preferMirror ? "已切回 GitHub" : "GitHub";
                Show(p.Percent == 100 ? $"正在校验更新包  ·  {source}" :
                    $"下载 {Available.Version}  ·  {source}  ·  {p.Percent}%");
            });
            var hash = await Task.Run(() => _github.DownloadAsync(Available, staged, progress, token, preferMirror), token);
            token.ThrowIfCancellationRequested();
            if (blocked?.Invoke() is string conflict) { Show(conflict); return; }
            Restarting = true;
            Show("正在备份设置和壁纸，完成后自动重启…");
            await Task.Run(() => UpdateInstaller.Prepare(id, Available.Version, hash));
            staged = null; // 已交给更新进程
            DeviceApp.Quit();
        }
        catch (OperationCanceledException)
        {
            Show(token.IsCancellationRequested ? "已取消，当前版本未更改。" : "连接超时，请稍后重试。");
        }
        catch (Exception ex)
        {
            Program.LogError(ex);
            if (Installing && ex is not IOException) Available = null;
            Show(ex switch
            {
                HttpRequestException => "无法连接 GitHub，请检查网络或稍后重试。",
                UnauthorizedAccessException => "当前目录不可写，请前往 GitHub 手动更新。",
                InvalidDataException => "更新包校验未通过，已停止更新。",
                IOException => "无法准备更新，请检查磁盘空间和目录权限。",
                _ => "无法验证版本信息，请稍后重试或前往 GitHub 查看。"
            });
        }
        finally
        {
            if (staged != null)
            {
                try { File.Delete(staged); }
                catch (Exception ex) { Program.LogError(ex); }
            }
            _operation = null;
            Restarting = Installing = _background = false;
            if (!_disposed) Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        Cancel();
        _github.Dispose();
    }
}
