using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Forms = System.Windows.Forms;

namespace PulsePad;

internal sealed class DesktopShot(Bitmap image, Rectangle desktop, Rectangle display) : IDisposable
{
    internal Bitmap Image { get; } = image;
    internal Rectangle Desktop { get; } = desktop;
    internal Rectangle Display { get; } = display;

    // A single capture per request, before displaying any selection controls.
    internal static DesktopShot Grab()
    {
        var desktop = Forms.SystemInformation.VirtualScreen;
        var active = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
        active.Offset(-desktop.X, -desktop.Y);
        var image = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var g = Graphics.FromImage(image);
            g.CopyFromScreen(desktop.Location, Point.Empty, desktop.Size, CopyPixelOperation.SourceCopy);
            return new(image, desktop, active);
        }
        catch { image.Dispose(); throw; }
    }

    internal void Copy(Rectangle area, Action<Forms.DataObject>? writer = null)
    {
        if (area.Width <= 0 || area.Height <= 0 || !new Rectangle(Point.Empty,Image.Size).Contains(area))
            throw new ArgumentOutOfRangeException(nameof(area));
        using var clipped = area.Size == Image.Size ? null : Image.Clone(area,PixelFormat.Format24bppRgb);
        var pixels = clipped ?? Image;
        var data = new Forms.DataObject();
        data.SetImage(pixels);
        using var encoded = new MemoryStream();
        pixels.Save(encoded, ImageFormat.Png);
        encoded.Position = 0;
        data.SetData("PNG", false, encoded);
        // Flush while both image representations are alive. Retry a busy clipboard.
        if (writer != null) writer(data);
        else Forms.Clipboard.SetDataObject(data, true, 6, 40);
    }

    public void Dispose() => Image.Dispose();
}
