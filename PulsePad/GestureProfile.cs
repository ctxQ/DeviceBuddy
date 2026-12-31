using System.IO;
using System.Text.Json;

namespace PulsePad;

internal enum Stroke
{
    Tap, Circle, HoldSlide, PairTap, Twist, PairLeft, PairRight, PairUp, PairDown, Close, Spread,
    ThreeTap, ThreeLeft, ThreeRight, ThreeUp, ThreeDown, PinchWindow,
    FourTap, FourLeft, FourRight, FourUp, FourDown, PinchLift, PinchHold
}

internal sealed record GestureSpec(Stroke Id, int Count, string Name, Command Default, bool Continuous=false);
internal sealed record ActionSpec(Command Id, string Name, string Group, bool Continuous=false);

internal sealed class GestureProfile
{
    internal static readonly GestureSpec[] Gestures =
    [
        new(Stroke.Tap,1,"轻点",Command.Toggle),
        new(Stroke.Circle,1,"画圈",Command.Rotate,true),
        new(Stroke.HoldSlide,1,"停留半秒后横滑",Command.Seek,true),
        new(Stroke.PairTap,2,"轻点",Command.Mute),
        new(Stroke.Twist,2,"旋转",Command.Rotate,true),
        new(Stroke.PairLeft,2,"向左滑",Command.Previous),
        new(Stroke.PairRight,2,"向右滑",Command.Next),
        new(Stroke.PairUp,2,"向上滑",Command.VolumeUp),
        new(Stroke.PairDown,2,"向下滑",Command.VolumeDown),
        new(Stroke.Close,2,"捏合",Command.Off),
        new(Stroke.Spread,2,"张开",Command.Off),
        new(Stroke.ThreeTap,3,"轻点",Command.Off),
        new(Stroke.ThreeLeft,3,"向左滑",Command.Rewind),
        new(Stroke.ThreeRight,3,"向右滑",Command.Forward),
        new(Stroke.ThreeUp,3,"向上滑",Command.Off),
        new(Stroke.ThreeDown,3,"向下滑",Command.Off),
        new(Stroke.PinchWindow,3,"捏合",Command.CopyWindow),
        new(Stroke.FourTap,4,"轻点",Command.Off),
        new(Stroke.FourLeft,4,"向左滑",Command.Off),
        new(Stroke.FourRight,4,"向右滑",Command.Off),
        new(Stroke.FourUp,4,"向上滑",Command.Off),
        new(Stroke.FourDown,4,"向下滑",Command.Off),
        new(Stroke.PinchLift,5,"捏合后抬手",Command.CopyScreen),
        new(Stroke.PinchHold,5,"捏合保持 0.55 秒",Command.SelectArea)
    ];

    internal static readonly ActionSpec[] Actions =
    [
        new(Command.Off,"不执行","关闭"),
        new(Command.Toggle,"播放 / 暂停","媒体"),
        new(Command.Mute,"静音 / 取消静音","媒体"),
        new(Command.Previous,"上一首","媒体"),
        new(Command.Next,"下一首","媒体"),
        new(Command.VolumeUp,"增大音量","媒体"),
        new(Command.VolumeDown,"减小音量","媒体"),
        new(Command.Rewind,"快退","媒体"),
        new(Command.Forward,"快进","媒体"),
        new(Command.CopyWindow,"复制活动窗口","截图"),
        new(Command.CopyScreen,"复制整个桌面","截图"),
        new(Command.SelectArea,"框选截图","截图"),
        new(Command.Back,"后退","浏览"),
        new(Command.BrowseForward,"前进","浏览"),
        new(Command.PrevTab,"上一个标签页","浏览"),
        new(Command.NextTab,"下一个标签页","浏览"),
        new(Command.TaskView,"任务视图","桌面"),
        new(Command.ShowDesktop,"显示 / 还原桌面","桌面"),
        new(Command.PrevDesktop,"上一个虚拟桌面","桌面"),
        new(Command.NextDesktop,"下一个虚拟桌面","桌面"),
        new(Command.Rotate,"调节音量","连续调节",true),
        new(Command.ReverseVolume,"反向调节音量","连续调节",true),
        new(Command.Seek,"调整进度","连续调节",true),
        new(Command.ReverseSeek,"反向调整进度","连续调节",true)
    ];

    // Only symbolic action IDs are persisted. Disabled and missing are different.
    public Dictionary<string,string> Bindings { get; init; } =
        Gestures.ToDictionary(g => g.Id.ToString(), g => g.Default.ToString());
    public int VolumeStep { get; set; } = 5;
    public int SeekStep { get; set; } = 10;
    public int Gain { get; set; } = 30;

    internal Command Get(Stroke stroke) => Enum.Parse<Command>(Bindings[stroke.ToString()]);
    internal Intent? Once(Stroke stroke) => Get(stroke) switch
    {
        Command.Off => null,
        Command.Rewind => new(Command.Seek,-SeekStep),
        Command.Forward => new(Command.Seek,SeekStep),
        Command.VolumeDown => new(Command.VolumeDown,-VolumeStep),
        Command.VolumeUp => new(Command.VolumeUp,VolumeStep),
        var cmd => new(cmd)
    };

    internal static string Location(bool hosted) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        hosted ? "BthBuddy" : "PulsePad", "gestures.json");

    internal static GestureProfile Parse(string json)
    {
        var profile=JsonSerializer.Deserialize<GestureProfile>(json) ?? throw new InvalidDataException();
        if(profile.Bindings==null || profile.VolumeStep is <1 or >20 ||
           profile.SeekStep is <1 or >60 || profile.Gain is <10 or >60 || profile.Gain%5!=0)
            throw new InvalidDataException();
        foreach(var spec in Gestures)
        {
            string key=spec.Id.ToString();
            if(!profile.Bindings.TryGetValue(key,out var value)) profile.Bindings[key]=spec.Default.ToString();
            else if(!Actions.Any(a=>a.Id.ToString()==value && (a.Id==Command.Off || a.Continuous==spec.Continuous)))
                throw new InvalidDataException();
        }
        if(profile.Bindings.Count!=Gestures.Length) throw new InvalidDataException();
        return profile;
    }

    internal static GestureProfile Load(string path, out bool damaged)
    {
        damaged=false;
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : new(); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
        {
            damaged=true;
            return new();
        }
        catch(InvalidDataException) { damaged=true; return new(); }
    }

    internal void Save(string path)
    {
        string json=JsonSerializer.Serialize(this);
        Parse(json);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(tmp,json);
            File.Move(tmp,path,true);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
}
