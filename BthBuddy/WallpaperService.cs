using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BthBuddy;

internal sealed record WallpaperState(WallpaperSettings Settings, WindowsMode? SystemMode, string Error)
{
    internal string TrayText => Error == null ? Settings.RuleText : "需要检查";
}

/// <summary>所有写入由同一后台 STA 线程执行，避免切换、保存和重试互相覆盖。</summary>
internal sealed class WallpaperService : IDisposable
{
    private sealed record Request(WallpaperSettings Edit, TaskCompletionSource<WallpaperState> Result);
    private readonly IWindowsColors _colors;
    private readonly IWallpaperDesktop _desktop;
    private readonly Thread _worker;
    private readonly AutoResetEvent _save = new(false);
    private readonly ManualResetEvent _stop = new(false);
    private readonly object _gate = new();
    private readonly int _settleMs;
    private Request _request;
    private bool _disposed, _started;
    private volatile WallpaperState _state;
    private WindowsMode? _applied;
    private string _loadError;

    internal WallpaperState State => _state;
    internal WallpaperStore Store { get; }
    internal event Action<WallpaperState> Changed;
    internal event Action<string> Warning;

    internal WallpaperService(WallpaperStore store, IWindowsColors colors, IWallpaperDesktop desktop,
                              int settleMs = 550)
    {
        Store = store;
        _colors = colors;
        _desktop = desktop;
        _settleMs = settleMs;
        WallpaperSettings settings;
        try { settings = store.Load(); }
        catch (Exception ex)
        {
            Program.LogError(ex);
            _loadError = "无法读取壁纸设置，已暂停切换。请打开壁纸设置重新保存。";
            settings = WallpaperSettings.Empty;
        }
        _state = new(settings, colors.Read(), _loadError);
        _worker = new Thread(Run) { IsBackground = true, Name = "设备助手 · 桌面壁纸" };
        _worker.SetApartmentState(ApartmentState.STA);
    }

    internal void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;
            _started = true;
            _worker.Start();
        }
    }

    internal Task<WallpaperState> SaveAsync(WallpaperSettings edit)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_started || _request != null) throw new InvalidOperationException("请稍后再保存壁纸设置。");
            var result = new TaskCompletionSource<WallpaperState>(TaskCreationOptions.RunContinuationsAsynchronously);
            _request = new(edit, result);
            _save.Set();
            return result.Task;
        }
    }

    private void Run()
    {
        try
        {
            var waits = new[] { _stop, _save, _colors.Changed };
            bool armed = _colors.Arm();
            if (_loadError != null) Warning?.Invoke(_loadError);
            int delay = _settleMs;
            while (true)
            {
                int which = WaitHandle.WaitAny(waits, delay);
                if (which == 0) break;
                if (which == 2)
                {
                    // Windows 整体主题可能连续写入多个字段，等待最后一项稳定。
                    armed = _colors.Arm();
                    delay = _settleMs;
                    continue;
                }
                if (!armed) armed = _colors.Arm();
                if (which == 1) ProcessSave();
                else Refresh(State.Settings, false);
                // 注册失败时才短周期读值。正常情况下每分钟复核一次，未变化不写桌面。
                delay = !armed ? 5000 : State.Error == null ? 60000 : 30000;
            }
        }
        catch (Exception ex)
        {
            Program.LogError(ex);
            Warning?.Invoke("壁纸服务已停止，请重新启动设备助手。");
        }
        finally
        {
            lock (_gate)
            {
                _disposed = true;
                _request?.Result.TrySetCanceled();
                _request = null;
            }
            Release();
        }
    }

    private void ProcessSave()
    {
        Request request;
        lock (_gate) request = _request;
        if (request == null) return;
        var previous = State.Settings;
        try
        {
            var saved = Store.Save(request.Edit);
            _loadError = null;
            Refresh(saved, true);
            try
            {
                // 只有确实替换了副本才需要核对当前桌面。
                if (previous.Light != saved.Light || previous.Dark != saved.Dark)
                    Store.ReleaseReplaced(previous, saved, _desktop.Read().Path);
            }
            catch (Exception ex) { Program.LogError(ex); }
            lock (_gate) _request = null;
            request.Result.TrySetResult(State);
        }
        catch (Exception ex)
        {
            lock (_gate) _request = null;
            request.Result.TrySetException(ex);
        }
    }

    private void Refresh(WallpaperSettings settings, bool manual)
    {
        WindowsMode? system = _colors.Read();
        var target = settings.Target(system);
        string error = _loadError;
        if (settings.Rule == WallpaperRule.FollowSystem && system == null)
            error = "暂时无法读取 Windows 颜色模式，稍后会自动重试。";
        if (target == null) _applied = null;
        else if (manual || _applied != target)
        {
            string label = target == WindowsMode.Light ? "浅色" : "深色";
            try
            {
                var image = settings.For(target.Value);
                if (image == null) throw new FileNotFoundException();
                // 手动提交时已校验过导入后的副本。启动、切换配色时重新检查，以免文件损坏。
                if (!manual) WallpaperPreview.Read(image.Path).Dispose();
                if (_stop.WaitOne(0)) return;
                _desktop.Apply(image.Path, settings.Layout);
                _applied = target;
            }
            catch (Exception ex)
            {
                _applied = null;
                error = ex is InvalidDataException or FileNotFoundException or DirectoryNotFoundException
                    ? label + "壁纸不可用，请打开壁纸设置重新选图。"
                    : "Windows 未能应用" + label + "壁纸，稍后会自动重试。";
                if (error != State.Error) Program.LogError(ex);
            }
        }
        var next = new WallpaperState(settings, system, error);
        var previous = State;
        _state = next;
        if (next != previous) Changed?.Invoke(next);
        if (!manual && error != null && error != previous.Error) Warning?.Invoke(error);
    }

    private void Release()
    {
        _colors.Dispose();
        _save.Dispose();
        _stop.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (!_started) { Release(); return; }
            _stop.Set();
        }
        if (Thread.CurrentThread != _worker) _worker.Join(2500);
    }
}
