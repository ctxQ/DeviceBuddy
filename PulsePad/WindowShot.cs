using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace PulsePad;

// Use the captured HWND as the source, not the pixels behind its rectangle.
// When a target is unavailable or protected, never substitute the whole desk.
internal static class WindowShot
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint hwnd, ref Guid iid);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd,out Bounds bounds);
    [DllImport("user32")] private static extern bool GetWindowDisplayAffinity(nint hwnd,out uint affinity);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd,StringBuilder name,int capacity);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out Bounds bounds,int size);
    [DllImport("d3d11")] private static extern int D3D11CreateDevice(nint adapter,int driver,nint software,uint flags,
        nint levels,uint count,uint version,out nint device,out uint feature,nint context);
    [DllImport("d3d11")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi,out nint device);

    internal static nint Foreground() => GetForegroundWindow();

    private static Rectangle WindowBounds(nint hwnd)
    {
        if (hwnd==0 || hwnd==GetShellWindow() || !IsWindowVisible(hwnd) || IsIconic(hwnd))
            throw new InvalidOperationException("Window unavailable");
        var name = new StringBuilder(128);
        if (GetClassNameW(hwnd,name,name.Capacity)==0 ||
            name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            throw new InvalidOperationException("Desktop or taskbar");
        if (GetWindowDisplayAffinity(hwnd,out uint affinity) && affinity!=0)
            throw new InvalidOperationException("Window excludes capture");
        if (DwmGetWindowAttribute(hwnd,9,out Bounds r,16)<0 && !GetWindowRect(hwnd,out r))
            throw new InvalidOperationException("No window bounds");
        return Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
    }

    private static GraphicsCaptureItem Item(nint hwnd)
    {
        var interop=GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        nint ptr=interop.CreateForWindow(hwnd,ref iid);
        if (ptr==0) throw new InvalidOperationException("No capture item");
        try { return GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    private static IDirect3DDevice GraphicsDevice()
    {
        const uint bgra=32, version=7;
        nint d3d=0,dxgi=0,projected=0;
        try
        {
            if (D3D11CreateDevice(0,1,0,bgra,0,0,version,out d3d,out _,0)<0)
                Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,5,0,bgra,0,0,version,out d3d,out _,0));
            var iid=new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d,in iid,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out projected));
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(projected);
        }
        finally
        {
            if (projected!=0) Marshal.Release(projected);
            if (dxgi!=0) Marshal.Release(dxgi);
            if (d3d!=0) Marshal.Release(d3d);
        }
    }

    internal static async Task<DesktopShot> GrabAsync(nint hwnd,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        Rectangle screen = WindowBounds(hwnd);
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException();
        var item=Item(hwnd);
        var size=item.Size;
        if (size.Width<=0 || size.Height<=0) throw new InvalidOperationException("Empty target");
        using var device=GraphicsDevice();
        using var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,2,size);
        using var session=pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled=false;
        session.StartCapture();
        var limit=Environment.TickCount64+1400;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            using var frame=pool.TryGetNextFrame();
            if (frame!=null)
            {
                var content=frame.ContentSize;
                using var cpu=await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface,BitmapAlphaMode.Ignore);
                stop.ThrowIfCancellationRequested();
                if (content.Width<=0 || content.Height<=0 || content.Width>cpu.PixelWidth || content.Height>cpu.PixelHeight)
                    throw new InvalidOperationException("Target changed size");
                var bytes=GC.AllocateUninitializedArray<byte>(checked(cpu.PixelWidth*cpu.PixelHeight*4));
                cpu.CopyToBuffer(bytes.AsBuffer());
                // Some compositors submit an uninitialized, fully transparent
                // surface first. Never report this as a successful copy.
                if (!bytes.AsSpan().ContainsAnyExcept((byte)0))
                {
                    if (Environment.TickCount64>=limit) throw new TimeoutException("Empty window frame");
                    continue;
                }
                var image=new Bitmap(content.Width,content.Height,PixelFormat.Format32bppRgb);
                try
                {
                    var area=new Rectangle(Point.Empty,image.Size);
                    var bits=image.LockBits(area,ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                    try
                    {
                        for (int y=0; y<content.Height; y++)
                            Marshal.Copy(bytes,y*cpu.PixelWidth*4,bits.Scan0+y*bits.Stride,content.Width*4);
                    }
                    finally { image.UnlockBits(bits); }
                    return new DesktopShot(image,screen,area);
                }
                catch { image.Dispose(); throw; }
            }
            if (Environment.TickCount64>=limit) throw new TimeoutException();
            await Task.Delay(12,stop);
        }
    }
}
