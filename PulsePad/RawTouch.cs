using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace PulsePad;

internal readonly record struct Finger(int Id, double X, double Y, double? Pressure = null,
    int? RawPressure = null, int? Width = null, int? Height = null);

internal sealed record Frame(Finger[] Fingers, bool Click, int? Force, int Rejected = 0);

// Register only the digitizer/touch-pad collection. Background delivery is
// explicitly scoped to an active remote session. No mouse/keyboard subscription.
internal sealed class RawTouch : IDisposable
{
    private readonly Dictionary<nint, PadDescriptor> pads = new();
    private readonly HwndSource source;
    private byte[] buffer = new byte[4096];
    private nint current;
    public PadDescriptor? Device { get; private set; }
    public int Maximum { get; private set; }
    public bool Registered { get; private set; }
    internal bool Background { get; private set; }
    internal int BackgroundFrames { get; private set; }
    public event Action? Changed;
    public event Action<Frame>? Received;
    private const uint RawHeader = 8 + 2 * 8; // x64
    private static readonly uint HeaderSize = IntPtr.Size == 8 ? RawHeader : 16;

    public RawTouch(HwndSource window)
    {
        source = window;
        source.AddHook(Handle);
        SetBackground(false);
        Refresh();
    }

    internal bool SetBackground(bool enable)
    {
        Background=false;
        var registration = new Native.Registration { Page = 13, Usage = 5, Flags = enable ? 0x2100u : 0x2000u, Window = source.Handle };
        // RIDEV_DEVNOTIFY, plus RIDEV_INPUTSINK only during a session.
        bool ok=Native.RegisterRawInputDevices(ref registration,1,(uint)Marshal.SizeOf<Native.Registration>());
        if(ok) { Registered=true; Background=enable; }
        Reset();
        return ok;
    }

    internal void Refresh()
    {
        pads.Clear();
        current = 0;
        foreach (var (handle, pad) in Enumerate()) pads.Add(handle, pad);
        Device = pads.Values.FirstOrDefault();
        var settings = new uint[11];
        settings[0] = 1; // TOUCHPAD_PARAMETERS_V1. Only consult the maximum number of contacts.
        Maximum = Native.SystemParametersInfoW(0xAE, 44, settings, 0) && settings[1] is > 0 and <= 64 ? (int)settings[1] : 0;
        Changed?.Invoke();
    }

    internal static IEnumerable<(nint Handle, PadDescriptor Pad)> Enumerate()
    {
        var size = (uint)Marshal.SizeOf<Native.DeviceListEntry>();
        uint count = 0;
        if (Native.GetRawInputDeviceList(null, ref count, size) != 0 || count is 0 or > 2048) yield break;
        var list = new Native.DeviceListEntry[count];
        uint total = Native.GetRawInputDeviceList(list, ref count, size);
        if (total > list.Length) yield break;
        for (int i = 0; i < total; i++)
            if (list[i].Type == 2 && PadDescriptor.Read(list[i].Handle) is {} pad)
                yield return (list[i].Handle, pad);
    }

    private nint Handle(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        // Leave WM_INPUT unhandled so DefWindowProc performs normal cleanup.
        // A change of registration flags can replay GIDC_ARRIVAL for every
        // existing collection. That isn't a disconnect and must not end a session.
        if (msg == 0xFE && ((wParam == 1 && !pads.ContainsKey(lParam)) ||
                            (wParam == 2 && pads.ContainsKey(lParam)))) Refresh();
        if (msg != 0xFF || (wParam != 0 && !(Background && wParam == 1)) || Received is null) return 0;
        uint size = (uint)buffer.Length;
        uint actual = Native.GetRawInputData(lParam, 0x10000003, buffer, ref size, HeaderSize);
        if (actual == uint.MaxValue && size > buffer.Length && size <= 1024 * 1024)
        {
            buffer = new byte[size];
            actual = Native.GetRawInputData(lParam, 0x10000003, buffer, ref size, HeaderSize);
        }
        if (actual > buffer.Length || actual < HeaderSize + 8 || BitConverter.ToUInt32(buffer) != 2) return 0;
        var device = IntPtr.Size == 8 ? (nint)BitConverter.ToInt64(buffer, 8) : BitConverter.ToInt32(buffer, 8);
        if (!pads.TryGetValue(device, out var pad))
        {
            if (PadDescriptor.Read(device) is not {} added) return 0;
            pads[device] = pad = added;
        }
        if (current != device)
        {
            current = device;
            pad.Reset();
            if (Device != pad) { Device = pad; Changed?.Invoke(); }
        }
        int offset = (int)HeaderSize;
        int length = BitConverter.ToInt32(buffer, offset);
        int count = BitConverter.ToInt32(buffer, offset + 4);
        offset += 8;
        if (length != pad.Length || count <= 0 || (long)length * count > actual - offset) return 0;
        for (int i = 0; i < count; i++, offset += length)
        {
            if (pad.Parse(buffer.AsSpan(offset, length)) is {} frame)
            {
                if (Background && wParam==1) BackgroundFrames++;
                Received?.Invoke(frame);
            }
        }
        return 0;
    }

    public void Reset() { foreach (var pad in pads.Values) pad.Reset(); }
    public void Dispose()
    {
        source.RemoveHook(Handle);
        if (!Registered) return;
        var remove = new Native.Registration { Page = 13, Usage = 5, Flags = 1 }; // RIDEV_REMOVE
        Native.RegisterRawInputDevices(ref remove, 1, (uint)Marshal.SizeOf<Native.Registration>());
        Registered = false;
    }
}

internal sealed class PadDescriptor
{
    internal readonly record struct Field(int Page, int Usage, int Link, ushort Index, byte Report, int Min, int Max,
        int PhysicalMin, int PhysicalMax, uint Unit, uint Exponent, int Bits, bool Button)
    {
        internal double? Millimeters {
            get {
                if (Unit is not (0x11 or 0x13) || PhysicalMax <= PhysicalMin) return null;
                int exponent = (int)(Exponent & 15);
                if (exponent > 7) exponent -= 16;
                return (PhysicalMax - (double)PhysicalMin) * Math.Pow(10, exponent) * (Unit == 0x11 ? 10 : 25.4);
            }
        }
        internal int Read(uint[] values)
        {
            uint raw = values[Index];
            if (Min < 0 && Bits is > 0 and < 32) return (int)(raw << (32 - Bits)) >> (32 - Bits);
            return (int)raw;
        }
        internal double Normalized(uint[] values) => Math.Clamp((Read(values) - (double)Min) / Math.Max(1, Max - (double)Min), 0, 1);
    }

    internal sealed record Slot(Field Id, Field Tip, Field X, Field Y, Field? Confidence, Field? Pressure, Field? Width, Field? Height);
    internal readonly byte[] Preparsed;
    private readonly byte[] report;
    private readonly Native.Data[] data;
    private readonly uint[] values;
    internal readonly List<Field> Fields;
    internal readonly List<Slot> Slots = new();
    internal readonly Field Count, Scan;
    internal readonly Field? Force, Click;
    public int Length => report.Length;
    public int Vendor { get; }
    public int Product { get; }
    public double? WidthMm => Slots[0].X.Millimeters;
    public double? HeightMm => Slots[0].Y.Millimeters;
    public double Ratio => WidthMm is > 0 && HeightMm is > 0 ? WidthMm.Value / HeightMm.Value : 1.55;
    public bool Pressure => Slots.Any(s => s.Pressure.HasValue);
    public bool Area => Slots.Any(s => s.Width.HasValue && s.Height.HasValue);

    private readonly List<Finger> fingers = new(8);
    private int remaining, time, rejected;
    private bool click;
    private int? force;
    private long lastPacket;

    private PadDescriptor(byte[] descriptor, List<Field> fields, int indices, int length, int vendor, int product)
    {
        Preparsed = descriptor;
        Vendor = vendor; Product = product;
        Fields = fields;
        report = new byte[length];
        data = new Native.Data[indices];
        values = new uint[indices];
        Count = fields.Find(f => f.Page == 13 && f.Usage == 0x54);
        var group = fields.Where(f => f.Report == Count.Report).ToList();
        Field? Find(int page, int usage, int? link = null)
        {
            foreach (var f in group)
                if (f.Page == page && f.Usage == usage && (link == null || f.Link == link)) return f;
            return null;
        }
        Scan = Find(13, 0x56) ?? default;
        Click = Find(9, 1);
        Force = Find(0x20, 0x494);
        if (Count.Page == 0) return;
        foreach (var id in group.Where(f => f is { Page: 13, Usage: 0x51 }).OrderBy(f => f.Index))
        {
            int link = id.Link;
            if (Find(13, 0x42, link) is {} tip && Find(1, 0x30, link) is {} x && Find(1, 0x31, link) is {} y)
                Slots.Add(new(id, tip, x, y, Find(13, 0x47, link), Find(13, 0x30, link), Find(13, 0x48, link), Find(13, 0x49, link)));
        }
    }

    internal static PadDescriptor? Read(nint device)
    {
        uint size = 32;
        var info = new byte[size]; info[0] = 32;
        if (Native.GetRawInputDeviceInfoW(device, 0x2000000B, info, ref size) != 32 ||
            BitConverter.ToUInt32(info, 20) != 0x0005000D) return null;
        size = 0;
        if (Native.GetRawInputDeviceInfoW(device, 0x20000005, null, ref size) != 0 || size is 0 or > 1048576) return null;
        var descriptor = new byte[size];
        if (Native.GetRawInputDeviceInfoW(device, 0x20000005, descriptor, ref size) != size) return null;
        ushort[] caps = new ushort[32];
        if (Native.HidP_GetCaps(descriptor, caps) != Native.Success || caps[0] != 5 || caps[1] != 13 ||
            caps[2] == 0 || caps[25] == 0) return null;
        List<Field> fields = new();
        foreach (bool button in new[] { false, true })
        {
            ushort n = caps[button ? 23 : 24];
            if (n == 0) continue;
            var array = new Native.Cap[n];
            int result = button ? Native.HidP_GetButtonCaps(0, array, ref n, descriptor) : Native.HidP_GetValueCaps(0, array, ref n, descriptor);
            if (result != Native.Success) return null;
            for (int i = 0; i < n; ++i)
            {
                var c = array[i];
                int entries = c.Range == 0 ? 1 : Math.Min(c.UsageEnd - c.Usage, c.IndexEnd - c.Index) + 1;
                for (int j = 0; j < entries && c.Index + j < caps[25]; j++)
                    fields.Add(new(c.Page, c.Usage + j, c.Link, (ushort)(c.Index + j), c.Report, c.Min, c.Max,
                        c.PhysicalMin, c.PhysicalMax, c.Unit, c.Exponent, c.Bits, button));
            }
        }
        var pad = new PadDescriptor(descriptor, fields, caps[25], caps[2], BitConverter.ToInt32(info, 8), BitConverter.ToInt32(info, 12));
        return pad.Slots.Count == 0 ? null : pad;
    }

    internal void Reset() { remaining = rejected = 0; fingers.Clear(); click = false; force = null; }
    internal Frame? Parse(ReadOnlySpan<byte> input)
    {
        if (input.Length != Length || input[0] != Count.Report) return null;
        input.CopyTo(report);
        uint count = (uint)data.Length;
        Array.Clear(data); // A button populates only the low byte of the HIDP_DATA union.
        if (Native.HidP_GetData(0, data, ref count, Preparsed, report, (uint)Length) != Native.Success)
        { Reset(); return null; }
        Array.Clear(values);
        for (int i = 0; i < count; ++i)
            if (data[i].Index < values.Length) values[data[i].Index] = data[i].Raw;
        int total = Count.Read(values);
        int stamp = Scan.Page == 0 ? 0 : Scan.Read(values);
        var now = Environment.TickCount64;
        // In a hybrid report only the first packet carries a nonzero contact count.
        // Count includes lifted and non-confident fingers. Consume them before filtering.
        if (total > 0)
        {
            Reset();
            if (total > 64) return null;
            remaining = total;
            time = stamp;
        }
        else if (remaining == 0 || stamp != time || now - lastPacket > 100)
        {
            Reset();
            return new Frame([], Click?.Read(values) == 1, Force?.Read(values));
        }
        lastPacket = now;
        click |= Click?.Read(values) == 1;
        force ??= Force?.Read(values);
        foreach (var slot in Slots)
        {
            if (remaining <= 0) break;
            --remaining;
            if (slot.Tip.Read(values) == 0) continue;
            if (slot.Confidence?.Read(values) == 0) { ++rejected; continue; }
            var id = slot.Id.Read(values);
            if (fingers.Exists(f => f.Id == id)) continue;
            fingers.Add(new(id, slot.X.Normalized(values), slot.Y.Normalized(values),
                slot.Pressure?.Normalized(values), slot.Pressure?.Read(values), slot.Width?.Read(values), slot.Height?.Read(values)));
        }
        if (remaining != 0) return null;
        fingers.Sort((a,b) => a.Id.CompareTo(b.Id));
        var frame = new Frame(fingers.ToArray(), click, force, rejected);
        Reset();
        return frame;
    }
}

internal static class Native
{
    internal const int Success = 0x00110000;
    [StructLayout(LayoutKind.Sequential)] internal struct Registration { public ushort Page, Usage; public uint Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)] internal struct DeviceListEntry { public nint Handle; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] internal struct Data { public ushort Index, Reserved; public uint Raw; }
    // HIDP_BUTTON_CAPS and HIDP_VALUE_CAPS share the first 16 bytes and the final union.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    internal struct Cap
    {
        [FieldOffset(0)] public ushort Page;
        [FieldOffset(2)] public byte Report;
        [FieldOffset(6)] public ushort Link;
        [FieldOffset(12)] public byte Range;
        [FieldOffset(18)] public ushort Bits;
        [FieldOffset(32)] public uint Exponent;
        [FieldOffset(36)] public uint Unit;
        [FieldOffset(40)] public int Min;
        [FieldOffset(44)] public int Max;
        [FieldOffset(48)] public int PhysicalMin;
        [FieldOffset(52)] public int PhysicalMax;
        [FieldOffset(56)] public ushort Usage;
        [FieldOffset(58)] public ushort UsageEnd;
        [FieldOffset(68)] public ushort Index;
        [FieldOffset(70)] public ushort IndexEnd;
    }

    [DllImport("user32.dll")] internal static extern bool SystemParametersInfoW(uint action, uint size, [In,Out] uint[] info, uint flags);
    [DllImport("user32.dll")] internal static extern bool RegisterRawInputDevices(ref Registration device, uint count, uint size);
    [DllImport("user32.dll")] internal static extern uint GetRawInputDeviceList([Out] DeviceListEntry[]? list, ref uint count, uint size);
    [DllImport("user32.dll")] internal static extern uint GetRawInputDeviceInfoW(nint device, uint command, [In,Out] byte[]? data, ref uint size);
    [DllImport("user32.dll")] internal static extern uint GetRawInputData(nint raw, uint command, [Out] byte[] buffer, ref uint size, uint header);
    [DllImport("hid.dll")] internal static extern int HidP_GetCaps(byte[] descriptor, [Out] ushort[] caps);
    [DllImport("hid.dll")] internal static extern int HidP_GetButtonCaps(int type, [Out] Cap[] caps, ref ushort count, byte[] descriptor);
    [DllImport("hid.dll")] internal static extern int HidP_GetValueCaps(int type, [Out] Cap[] caps, ref ushort count, byte[] descriptor);
    [DllImport("hid.dll")] internal static extern int HidP_GetData(int type, [In,Out] Data[] entries, ref uint count,
        byte[] descriptor, byte[] report, uint length);
}
