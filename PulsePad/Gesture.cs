using System.Windows;

namespace PulsePad;

internal enum Command { Rotate, Toggle, Mute, Previous, Next, PreviewSeek, Seek, Cancel, Ignore,
    PinchReady, CopyScreen, SelectArea, CopyWindow, Off, ReverseVolume, ReverseSeek,
    VolumeUp, VolumeDown, Forward, Rewind, Back, BrowseForward, PrevTab, NextTab,
    TaskView, ShowDesktop, PrevDesktop, NextDesktop }
internal readonly record struct Intent(Command Kind, double Value = 0);

internal sealed class Gesture
{
    private enum Phase { Idle, Single, Pair, Knob, Twist, Seek, Multi, Consumed }
    private Phase phase;
    private readonly CapturePinch pinch = new();
    internal GestureProfile Profile { get; set; } = new();
    internal Intent? Tick(long now) => MapPinch(pinch.Tick(now));
    internal Knob Circle { get; } = new();
    internal double WidthMm { get; set; } = 120;
    internal double HeightMm { get; set; } = 78;
    private long began;
    private int id, other;
    private Point start, second;
    private double excursion, seek, turns;
    private Vector axis;
    private Finger[]? group;
    private long groupStart;
    private bool pinching, lifting;
    private Stroke? swipe;
    internal bool Active => phase != Phase.Idle;
    internal bool Turning => phase is Phase.Knob or Phase.Twist;

    internal void Reset()
    {
        phase = Phase.Idle;
        pinch.Reset();
        excursion = seek = turns = 0;
        group = null;
        pinching = lifting = false;
        swipe = null;
        Circle.Reset();
    }

    private Point Pos(Finger f) => new(f.X * WidthMm, f.Y * HeightMm);

    private Intent? MapPinch(Intent? raw) => raw?.Kind switch
    {
        Command.CopyWindow => Profile.Once(Stroke.PinchWindow),
        Command.CopyScreen => Profile.Once(Stroke.PinchLift),
        Command.SelectArea => Profile.Once(Stroke.PinchHold),
        _ => raw
    };

    // A directional swipe requires every contact to travel in the same direction.
    private static int Direction(Vector delta) =>
        Math.Abs(delta.X)>13 && Math.Abs(delta.Y)<.65*Math.Abs(delta.X) ? (delta.X<0 ? 0 : 1) :
        Math.Abs(delta.Y)>13 && Math.Abs(delta.X)<.65*Math.Abs(delta.Y) ? (delta.Y<0 ? 2 : 3) : -1;

    private Intent? Multi(Frame frame,long now)
    {
        var tips=frame.Fingers;
        int n=tips.Length;
        bool entering=phase!=Phase.Multi;
        phase=Phase.Multi;
        var capture=pinch.Feed(frame,now,WidthMm,HeightMm);
        // Contraction owns the whole contact sequence, even if the mapped action is off.
        if(capture!=null) pinching=true;
        if(pinching) return MapPinch(capture);
        if(group==null || n>group.Length)
        {
            group=tips.ToArray();
            groupStart=now;
            excursion=0;
            lifting=false;
            swipe=null;
            return entering ? new(Command.Ignore) : null;
        }
        if(group.Length>4) return null;
        if(n<group.Length)
        {
            lifting=true;
            foreach(var tip in tips)
                if(!group.Any(f=>f.Id==tip.Id)) { phase=Phase.Consumed; return null; }
            if(n>0) return null;
            // Wait until all fingers lift so a 4th or 5th arriving late cancels a swipe.
            if(swipe.HasValue) return Profile.Once(swipe.Value);
            return now-groupStart is >=25 and <=330 && excursion<3.5
                ? Profile.Once(group.Length==3 ? Stroke.ThreeTap : Stroke.FourTap) : null;
        }
        if(lifting) { phase=Phase.Consumed; return null; }
        int direction=-1;
        for(int i=0;i<n;i++)
        {
            if(tips[i].Id!=group[i].Id) { phase=Phase.Consumed; return null; }
            var delta=Pos(tips[i])-Pos(group[i]);
            excursion=Math.Max(excursion,delta.Length);
            int d=Direction(delta);
            direction=i==0 ? d : d==direction ? d : -1;
        }
        if(direction>=0 && now-groupStart<=750)
            swipe=(n==3 ? Stroke.ThreeLeft : Stroke.FourLeft)+direction;
        return null;
    }

    internal Intent? Feed(Frame frame, long now)
    {
        var fingers = frame.Fingers;
        long dt = now - began;
        if(frame.Rejected!=0 || fingers.Length>5)
        {
            bool notify=phase is not (Phase.Multi or Phase.Consumed);
            pinch.Reset();
            phase=Phase.Consumed;
            return notify ? new(Command.Ignore) : null;
        }
        if(phase==Phase.Consumed)
        {
            if(fingers.Length==0) Reset();
            return null;
        }
        if (fingers.Length > 2 || phase==Phase.Multi)
        {
            if(Turning || phase==Phase.Seek) { phase=Phase.Consumed; return new(Command.Cancel); }
            var action=Multi(frame,now);
            if(fingers.Length==0) Reset();
            return action;
        }
        if (fingers.Length == 0)
        {
            var result = Finish(dt);
            Reset();
            return result;
        }
        var a = Pos(fingers[0]);
        if (phase == Phase.Idle)
        {
            id = fingers[0].Id;
            began = now;
            phase = Phase.Single;
            start = a;
            dt = 0;
            Circle.Feed(a);
        }
        if (fingers.Length == 1)
        {
            if (phase is Phase.Pair or Phase.Twist)
            {
                var result = Finish(dt);
                phase = Phase.Consumed;
                return result;
            }
            if (id != fingers[0].Id) { phase = Phase.Consumed; return new(Command.Cancel); }
            var shift = a - start;
            if (phase == Phase.Single && dt >= 480 && excursion < 2.8) phase = Phase.Seek;
            excursion = Math.Max(excursion, shift.Length);
            if (phase == Phase.Seek)
            {
                double position=shift.X/50;
                return Continuous(Stroke.HoldSlide,(position-turns)*Math.Tau);
            }
            double delta = Circle.Feed(a);
            if (delta == 0) return null;
            phase = Phase.Knob;
            return Continuous(Stroke.Circle,delta);
        }

        var b = Pos(fingers[1]);
        if (phase == Phase.Single && excursion < 4.5)
        {
            start = a; second = b;
            axis = b - a;
            id = fingers[0].Id; other = fingers[1].Id;
            phase = Phase.Pair;
            Circle.Reset();
            return null;
        }
        if (phase is not (Phase.Pair or Phase.Twist) || id != fingers[0].Id || other != fingers[1].Id)
        { phase = Phase.Consumed; return new(Command.Cancel); }

        var da = a - start; var db = b - second;
        excursion = Math.Max(excursion, Math.Max(da.Length, db.Length));
        var span = b - a;
        if (axis.Length > 9 && span.Length > 9)
        {
            var turn = Knob.Angle(axis, span);
            if (phase == Phase.Twist || Math.Abs(turn) > .22)
            {
                phase = Phase.Twist;
                axis = span;
                return Math.Abs(turn) is >0 and <.85 ? Continuous(Stroke.Twist,turn) : null;
            }
        }
        if (phase==Phase.Pair)
        {
            int direction=Direction(da);
            if(direction>=0 && Direction(db)==direction)
            {
                phase=Phase.Consumed;
                return Profile.Once(Stroke.PairLeft+direction);
            }
            if(axis.Length>8 && Math.Abs(span.Length-axis.Length)>12 && (da+db).Length<10 &&
               Math.Min(da.Length,db.Length)>3)
            {
                phase=Phase.Consumed;
                return Profile.Once(span.Length<axis.Length ? Stroke.Close : Stroke.Spread);
            }
        }
        return null;
    }

    private Intent? Continuous(Stroke stroke,double angle)
    {
        turns+=angle/Math.Tau;
        var cmd=Profile.Get(stroke);
        if(cmd==Command.Off || angle==0) return null;
        if(cmd is Command.Rotate or Command.ReverseVolume)
            return new(Command.Rotate,cmd==Command.Rotate ? angle : -angle);
        double next=Math.Truncate(turns*(cmd==Command.Seek ? 30 : -30));
        if(next==seek) return null;
        seek=next;
        return new(Command.PreviewSeek,seek);
    }

    private Intent? Finish(long dt) => phase switch {
        Phase.Single when dt is >= 14 and <= 290 && excursion < 3.1 => Profile.Once(Stroke.Tap),
        Phase.Pair when dt is >= 14 and <= 345 && excursion < 4 => Profile.Once(Stroke.PairTap),
        Phase.Seek or Phase.Twist or Phase.Knob when Math.Abs(seek)>=2 => new(Command.Seek,seek),
        Phase.Seek or Phase.Twist or Phase.Knob when seek!=0 => new(Command.Cancel),
        _ => null
    };
}
