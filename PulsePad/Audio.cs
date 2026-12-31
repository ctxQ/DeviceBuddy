using System.Runtime.InteropServices;
using Windows.Media.Control;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace PulsePad;

// Never change mute implicitly when moving the volume. Recheck the current
// default endpoint each poll, including when Bluetooth headphones reconnect.
internal sealed class Audio : IDisposable
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class EnumeratorClass { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint mask, out nint collection);
        void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(ref Guid iid, uint clsctx, nint activation, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        void OpenPropertyStore(int mode, out nint store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        void RegisterControlChangeNotify(nint p);
        void UnregisterControlChangeNotify(nint p);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float level, nint context);
        void SetMasterVolumeLevelScalar(float level, nint context);
        void GetMasterVolumeLevel(out float level);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float level, nint context);
        void SetChannelVolumeLevelScalar(uint channel, float level, nint context);
        void GetChannelVolumeLevel(uint channel, out float level);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    private IDeviceEnumerator? devices;
    private IEndpointVolume? volume;
    private string? identity;
    public int? Level { get; private set; }
    public bool Muted { get; private set; }
    internal static int Step(int level, int delta) => Math.Clamp(level + delta, 0, 100);

    public bool Read()
    {
        IDevice? next = null;
        try
        {
            devices ??= (IDeviceEnumerator)new EnumeratorClass();
            devices.GetDefaultAudioEndpoint(0, 1, out next); // eRender, eMultimedia
            next.GetId(out var id);
            if (volume == null || identity != id)
            {
                Disconnect();
                var guid = typeof(IEndpointVolume).GUID;
                next.Activate(ref guid, 23, 0, out var obj);
                volume = (IEndpointVolume)obj;
                identity = id;
            }
            volume.GetMasterVolumeLevelScalar(out var val);
            volume.GetMute(out bool muted);
            Level = Math.Clamp((int)Math.Round(val * 100f),0,100);
            Muted = muted;
            return true;
        }
        catch (Exception) { Disconnect(); return false; }
        finally { if (next != null) Marshal.ReleaseComObject(next); }
    }

    public bool Execute(bool toggleMute, int steps)
    {
        if (!Read() || volume == null || !Level.HasValue) return false;
        try
        {
            if (toggleMute) volume.SetMute(!Muted,0);
            else
            {
                int target = Step(Level.Value, steps);
                if(target != Level.Value) volume.SetMasterVolumeLevelScalar(target / 100f, 0);
            }
            return Read();
        }
        catch (COMException) { Disconnect(); return false; }
    }

    private void Disconnect()
    {
        if (volume!=null) Marshal.ReleaseComObject(volume);
        volume = null; identity = null; Level = null; Muted = false;
    }
    public void Dispose()
    {
        Disconnect();
        if(devices!=null) Marshal.ReleaseComObject(devices);
        devices=null;
    }
}

internal sealed class Media
{
    private Manager? manager;
    private Session? session;
    private bool fetching, sending;
    private long nextAttempt;
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public bool Playing { get; private set; }
    public bool Available => session != null;
    public double Duration { get; private set; }
    public double Position { get; private set; }
    public bool CanSeek { get; private set; }
    private double origin;
    private long version;

    public void Reset()
    {
        version++;
        session = null;
        Playing = CanSeek = false;
        Title = Artist = "";
        Duration = Position = origin = 0;
    }

    public async Task Poll()
    {
        if(fetching) return;
        var revision = version;
        fetching = true;
        try
        {
            if(manager==null)
            {
                if (Environment.TickCount64 < nextAttempt) return;
                nextAttempt = Environment.TickCount64 + 5000;
                manager = await Manager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            }
            if(revision != version) return;
            var current = manager?.GetCurrentSession();
            if(current == null) { Reset(); return; }
            var info=current.GetPlaybackInfo();
            var timeline=current.GetTimelineProperties();
            var meta = await current.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            if (revision != version) return;
            session = current;
            Title = string.IsNullOrWhiteSpace(meta?.Title) ? "当前媒体" : meta.Title;
            Artist = string.IsNullOrWhiteSpace(meta?.Artist) ? "Windows 媒体会话" : meta.Artist;
            Playing = info.PlaybackStatus == Playback.Playing;
            origin = timeline.StartTime.TotalSeconds;
            Duration = Math.Max(0,(timeline.EndTime-timeline.StartTime).TotalSeconds);
            CanSeek = info.Controls.IsPlaybackPositionEnabled && Duration > 0;
            var age = (DateTimeOffset.UtcNow-timeline.LastUpdatedTime).TotalSeconds;
            var advance = Playing && age is >= 0 and < 86400 ? age * (info.PlaybackRate ?? 1) : 0;
            Position = Math.Clamp(timeline.Position.TotalSeconds-origin+advance,0,Duration);
        }
        catch (Exception) { Reset(); manager=null; }
        finally { fetching=false; }
    }

    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, int msg, nint wParam, nint lParam);
    public async Task<string> Perform(nint hwnd, Command command, double? target=null)
    {
        if(sending) return "播放器正在响应";
        var active = session;
        if(command==Command.Seek && (active==null || !CanSeek)) return "此播放器不支持调整进度";
        if(active==null)
        {
            int code = command switch { Command.Toggle=>14, Command.Next=>11, Command.Previous=>12, _=>0 };
            if (code!=0) DefWindowProcW(hwnd,0x319,hwnd,(nint)(code<<16));
            return "已发送系统媒体键";
        }
        sending=true;
        try
        {
            var info=active.GetPlaybackInfo();
            var controls=info.Controls;
            Windows.Foundation.IAsyncOperation<bool>? action = command switch {
                Command.Toggle when controls.IsPlayPauseToggleEnabled => active.TryTogglePlayPauseAsync(),
                Command.Toggle when info.PlaybackStatus==Playback.Playing && controls.IsPauseEnabled => active.TryPauseAsync(),
                Command.Toggle when info.PlaybackStatus!=Playback.Playing && controls.IsPlayEnabled => active.TryPlayAsync(),
                Command.Next when controls.IsNextEnabled => active.TrySkipNextAsync(),
                Command.Previous when controls.IsPreviousEnabled => active.TrySkipPreviousAsync(),
                Command.Seek when controls.IsPlaybackPositionEnabled && target.HasValue =>
                    active.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(origin+Math.Clamp(target.Value,0,Duration)).Ticks),
                _=>null
            };
            if(action==null) return "当前播放器未开放此操作";
            bool success = await action.AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            return !success ? "播放器没有接受此操作" : command switch {
                Command.Previous=>"上一首", Command.Next=>"下一首", Command.Seek=>"已调整进度",
                _=>info.PlaybackStatus==Playback.Playing?"已暂停":"已播放"
            };
        }
        catch(Exception) { return "播放器暂时没有响应"; }
        finally { sending=false; }
    }
}
