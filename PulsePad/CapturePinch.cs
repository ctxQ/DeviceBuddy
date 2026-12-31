namespace PulsePad;

// Compare inter-finger distances in physical mm. Translation and rotation
// preserve them. Once a fourth finger lands, three fingers cannot trigger
// an active-window shot until the whole hand has been lifted.
internal sealed class CapturePinch
{
    internal const int HoldMs = 550;
    private enum State { Idle, Tracking, Closed, Releasing, Done }
    private State state;
    private readonly int[] ids = new int[5];
    private readonly double[] baseline = new double[10];
    private readonly Finger[] start = new Finger[5];
    private int peak;
    private double span;
    private long started, closed, released, lastSample;
    private int remaining;

    internal bool Active => state != State.Idle;
    internal void Reset() { state = State.Idle; peak = 0; }
    private Intent? End(Command? action = null)
    {
        state = State.Done;
        return action.HasValue ? new Intent(action.Value) : null;
    }

    // Also called by the UI timer because a resting hand may stop sending movement.
    internal Intent? Tick(long now)
    {
        if (state != State.Closed) return null;
        if (now - lastSample > 850) return End();
        // Briefly allow a fourth/fifth finger to arrive. A quick release can
        // commit a three-finger pinch earlier, without waiting for this timer.
        if (peak == 3) return now - closed >= 80 ? End(Command.CopyWindow) : null;
        return now - closed >= HoldMs ? End(Command.SelectArea) : null;
    }

    internal Intent? Feed(Frame frame, long now, double width, double height)
    {
        var tips = frame.Fingers;
        int n = tips.Length;
        if (state == State.Done) return null;
        if (frame.Rejected != 0 || n > 5 || (Active && now - lastSample > 850)) return End();
        lastSample = now;
        if (n > peak)
        {
            peak = n;
            state = State.Idle;
        }
        if (peak == 4 || peak < 3) return null;
        if (n < peak)
        {
            if (state == State.Idle) return null;
            foreach (var tip in tips)
                if (Array.IndexOf(ids, tip.Id, 0, peak) < 0) return End();
            if (state == State.Closed)
            {
                if (peak == 3) return End(Command.CopyWindow);
                if (now - closed >= HoldMs) return End(Command.SelectArea);
                state = State.Releasing;
                released = now;
                remaining = 5;
            }
            if (state != State.Releasing || now - released > 420 || n > remaining) return End();
            remaining = n;
            return n == 0 ? End(Command.CopyScreen) : null;
        }
        if (state == State.Releasing) return End();
        // RawTouch delivers contacts sorted by ID. Do not join unrelated touches.
        for (int i = 0; i < n; i++)
        {
            if (i > 0 && tips[i].Id <= tips[i - 1].Id) return End();
            if (state == State.Idle) ids[i] = tips[i].Id;
            else if (ids[i] != tips[i].Id) return End();
        }
        Span<double> distances = stackalloc double[10];
        double average = 0;
        int k = 0;
        for (int i = 0; i < n; i++)
        for (int j = i + 1; j < n; j++)
        {
            double dx = (tips[i].X - tips[j].X) * width, dy = (tips[i].Y - tips[j].Y) * height;
            average += distances[k++] = Math.Sqrt(dx * dx + dy * dy);
        }
        average /= k;
        if (state == State.Idle || (state == State.Tracking && average > span + .8))
        {
            state = State.Tracking;
            started = now;
            span = average;
            distances[..k].CopyTo(baseline);
            tips.CopyTo(start,0);
            return null;
        }
        if (state == State.Closed)
        {
            // Spreading back out before the hold finishes cancels the gesture.
            if (average > span * .90) return End();
            return Tick(now);
        }
        bool three = n == 3;
        if (now - started < 30 || span < (three ? 13 : 18) ||
            span - average < (three ? Math.Max(4.5, span * .215) : Math.Max(5.8, span * .20)))
            return null;
        int inward = 0;
        for (int i = 0; i < k; i++)
            if (baseline[i] - distances[i] >= (three ? 1.8 : 2.3)) inward++;
        if (inward < (three ? 2 : 6)) return null;
        if (three)
        {
            // Require motion toward the hand center by at least two fingers.
            double cx = (start[0].X+start[1].X+start[2].X)/3;
            double cy = (start[0].Y+start[1].Y+start[2].Y)/3;
            int moving = 0;
            for (int i=0; i<3; i++)
            {
                double vx = (cx-start[i].X)*width, vy = (cy-start[i].Y)*height;
                double travel = (tips[i].X-start[i].X)*width*vx + (tips[i].Y-start[i].Y)*height*vy;
                if (travel > 1.5*Math.Sqrt(vx*vx+vy*vy)) moving++;
            }
            if (moving < 2) return null;
        }
        closed = now;
        state = State.Closed;
        return new(Command.PinchReady,n);
    }
}
