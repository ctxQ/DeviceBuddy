using System.Runtime.InteropServices;
using System.Windows.Input;

namespace PulsePad;

// Only the predefined chords below can be selected. Never read keys typed by the user.
internal static class PadShortcuts
{
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Key, Scan;
        public uint Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] events, int size);

    internal static Key[] KeysFor(Command action) => action switch
    {
        Command.Back => [Key.LeftAlt,Key.Left],
        Command.BrowseForward => [Key.LeftAlt,Key.Right],
        Command.PrevTab => [Key.LeftCtrl,Key.PageUp],
        Command.NextTab => [Key.LeftCtrl,Key.PageDown],
        Command.TaskView => [Key.LWin,Key.Tab],
        Command.ShowDesktop => [Key.LWin,Key.D],
        Command.PrevDesktop => [Key.LWin,Key.LeftCtrl,Key.Left],
        Command.NextDesktop => [Key.LWin,Key.LeftCtrl,Key.Right],
        _ => []
    };

    internal static bool Send(Command action)
    {
        var keys=KeysFor(action);
        if(keys.Length==0 || Keyboard.Modifiers!=ModifierKeys.None) return false;
        static Input Stroke(Key key,bool up)
        {
            bool extended=key is Key.Left or Key.Right or Key.LWin or Key.PageUp or Key.PageDown;
            var keyboard=new KeyboardInput {Key=(ushort)KeyInterop.VirtualKeyFromKey(key),Flags=(extended?1u:0u)|(up?2u:0u)};
            return new Input { Type=1, Data=new InputData { Keyboard=keyboard } };
        }
        var events=keys.Select(k=>Stroke(k,false)).Concat(keys.Reverse().Select(k=>Stroke(k,true))).ToArray();
        int size=Marshal.SizeOf<Input>();
        uint sent=SendInput((uint)events.Length,events,size);
        if(sent==events.Length) return true;
        if(sent>0)
        {
            int held=Math.Min((int)sent,events.Length-(int)sent);
            SendInput((uint)held,events[^held..],size);
        }
        return false;
    }
}
