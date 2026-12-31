using System.Windows;
using PulsePad;

internal static partial class Program
{
    static partial void OtherChecks(string[] args);
    static partial void RunOtherChecks(string[] args)
    {
        var gesture = new Gesture { WidthMm=126.9, HeightMm=82 };
        long t = 0;
        Intent? Send(params Point[] points) => gesture.Feed(new Frame(
            points.Select((p,i)=>new Finger(i,p.X/126.9,p.Y/82)).ToArray(),false,null), t+=10);
        foreach(var (x,y,r,d,step) in new[] { (31,26,13,1,7), (84,43,28,-1,4), (72,32,22,1,2), (34,22,6,-1,9), (60,40,31,1,12) })
        {
            var rand = new Random(r);
            Point Location(int i)
            {
                double a = (20+i*d)*Math.PI/180;
                return new(x+r*Math.Cos(a)+.08*rand.NextDouble(), y+r*Math.Sin(a)+.11*rand.NextDouble());
            }
            double total=0, reverse=0;
            for(int i=0;i<=720;i+=step)
                if(Send(Location(i)) is {Kind:Command.Rotate} turn) total += turn.Value;
            for(int i=720;i>=360;i-=step)
                if(Send(Location(i)) is {Kind:Command.Rotate} turn) reverse += turn.Value;
            Check(Math.Abs(total/Math.Tau-2*d)<.12 && Math.Abs(reverse/Math.Tau+d)<.09 &&
                  Send()==null,$"r={r}mm turns={total/Math.Tau:F3}, reversal={reverse/Math.Tau:F3}");
        }
        var count=0;
        for(int i=0;i<200;i++)
            if(Send(new Point(4+i*.55,34+i*.1+Math.Sin(i*.5)*.3))!=null) count++;
        Check(count==0 && Send()==null,"no volume change on noisy straight line");
        Send(new Point(45,30)); t+=50; Check(Send()?.Kind==Command.Toggle,"play/pause");
        Send(new Point(40,30)); Send(new Point(40,30), new Point(60,30));
        Check(Send(new Point(40,30))?.Kind==Command.Mute && Send()==null,"staggered two finger release");
        foreach(int dir in new[]{1,-1})
        {
            Send(new Point(50,30),new Point(85,30));
            Check(Send(new Point(50+dir*15,30),new Point(85+dir*15,30))?.Kind==(dir>0?Command.Next:Command.Previous) &&
                Send(new Point(50,30))==null && Send()==null,"two finger swipe emitted once");
        }
        Send(new Point(25,30)); t+=510;
        Check(Send(new Point(58,30)) is {Kind:Command.PreviewSeek, Value:19} && Send() is {Kind:Command.Seek, Value:19},"hold, seek preview and commit");
        Send(new Point(55,24), new Point(80,24));
        Check(Send(new Point(55,18), new Point(80,30)) is {Kind:Command.Rotate,Value:>0} && Send()==null, "two-finger twist");
        Check(Send(new Point(10,10),new Point(20,20),new Point(32,32))?.Kind==Command.Ignore && Send()==null,"ignore extra fingers");
        OtherChecks(args);
    }
}
