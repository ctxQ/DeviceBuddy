using System.Windows;

namespace PulsePad;

// The pad reports Y toward the bottom edge. In that coordinate system a
// positive cross product represents clockwise rotation.
internal sealed class Knob
{
    private readonly List<Point> samples = new(128);
    private Point center;
    private double radius;
    private double length;
    private int sinceFit;
    public bool Tracking { get; private set; }
    public Point Center => center;
    public double Radius => radius;
    public static double Angle(Vector from, Vector to) =>
        Math.Atan2(Vector.CrossProduct(from, to), Vector.Multiply(from, to));

    public void Reset()
    {
        samples.Clear();
        length = radius = 0;
        sinceFit = 0;
        Tracking = false;
    }

    public double Feed(Point p)
    {
        if (samples.Count == 0) { samples.Add(p); return 0; }
        Point prev = samples[^1];
        double d = (p - prev).Length;
        if (d < .62) return 0;
        if (d > 19) { Reset(); samples.Add(p); return 0; }
        samples.Add(p);
        length += d;
        var horizon = Tracking ? Math.Clamp(radius * 3.8, 27, 128) : 80;
        while (samples.Count > 5 && (length > horizon || samples.Count > 160))
        {
            length -= (samples[1] - samples[0]).Length;
            samples.RemoveAt(0);
        }
        if (!Tracking)
        {
            if (length < 7 || samples.Count < 5) return 0;
            if (!Fit(out var c, out var r, out var error) || r < 5.2 || r > 68 ||
                length < r * .79 || error > Math.Max(.24, r * .038)) return 0;

            // A pronounced bow protects straight swipes from fitting a huge circle.
            var chord = p - samples[0];
            double sag = 0, total = 0, travel = 0;
            for (int i = 1; i < samples.Count; ++i)
            {
                sag = Math.Max(sag, Math.Abs(Vector.CrossProduct(samples[i]-samples[0],chord)) / Math.Max(.01,chord.Length));
                double a = Angle(samples[i-1] - c, samples[i] - c);
                total += a; travel += Math.Abs(a);
            }
            if (sag < 1.05 || Math.Abs(total) < .80 || Math.Abs(total) < travel * .88 ||
                travel > 3.8 || Math.Abs(length - r * travel) > .17 * length) return 0;
            Tracking = true;
            center = c; radius = r;
            return Math.Clamp(total, -1.25, 1.25);
        }

        // Estimate the angular displacement about ONE center for both samples.
        // Re-fitting may move that center slightly, but must never add rotation.
        double delta = Angle(prev - center, p - center);
        var distance = (p - center).Length;
        if (distance < .38 * radius || distance > 1.85 * radius || Math.Abs(delta) > 1.15)
        {
            Reset();
            samples.Add(p);
            return 0;
        }
        if (++sinceFit >= 3 && Fit(out var next, out var size, out var rms))
        {
            sinceFit = 0;
            if (size is >= 5 and <= 72 && rms < .14 * size && (next - center).Length < radius * .65)
            {
                center += (next - center) * .23;
                radius += (size - radius) * .23;
            }
        }
        return delta;
    }

    // Algebraic least squares circle in mean-centered coordinates, in millimeters.
    private bool Fit(out Point c, out double r, out double error)
    {
        c = default; r = error = 0;
        double sx = 0, sy = 0;
        foreach (var point in samples) { sx += point.X; sy += point.Y; }
        Point mean = new(sx / samples.Count, sy / samples.Count);
        double xx=0, yy=0, xy=0, xq=0, yq=0;
        foreach (var point in samples)
        {
            var v = point - mean;
            xx += v.X * v.X; yy += v.Y * v.Y; xy += v.X * v.Y;
            xq += v.X * v.LengthSquared; yq += v.Y * v.LengthSquared;
        }
        double det = xx * yy - xy * xy;
        if (det < 1e-5 * (xx+yy) * (xx+yy)) return false;
        c = mean + new Vector((yy*xq - xy*yq)/(2*det), (xx*yq - xy*xq)/(2*det));
        r = Math.Sqrt((xx+yy)/samples.Count + (c-mean).LengthSquared);
        foreach (var point in samples) { double e = (point-c).Length - r; error += e*e; }
        error = Math.Sqrt(error / samples.Count);
        return true;
    }
}
