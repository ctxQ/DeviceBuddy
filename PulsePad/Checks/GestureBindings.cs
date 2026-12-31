using PulsePad;
using System.IO;
using System.Text.Json;

internal static partial class Program
{
    private static void CheckBindings()
    {
        var g=new Gesture {WidthMm=126.9,HeightMm=82};
        var p=g.Profile;
        void Bind(Stroke key,Command value)=>p.Bindings[key.ToString()]=value.ToString();
        Check(GestureProfile.Gestures.Length==24 && p.Bindings.Count==24,"24 unique gesture slots");
        Check(GestureProfile.Gestures.All(x=>p.Get(x.Id)==x.Default),"all defaults match the editor");
        foreach(var s in GestureProfile.Gestures)
        {
            foreach(var a in GestureProfile.Actions.Where(a=>a.Continuous==s.Continuous || a.Id==Command.Off))
            {
                Bind(s.Id,a.Id);
                var profile=GestureProfile.Parse(JsonSerializer.Serialize(p));
                if(profile.Get(s.Id)!=a.Id) throw new InvalidOperationException("Binding changed");
            }
            Bind(s.Id,s.Default);
        }
        Check(true,"all compatible action pairs round-trip");
        foreach(var invalid in new[]{"{\"Bindings\":{\"Circle\":\"CopyScreen\"}}","{\"Bindings\":{\"Tap\":\"Seek\"}}",
            "{\"SeekStep\":0}","{\"VolumeStep\":21}","{\"Gain\":65}","{\"Bindings\":{\"Tap\":\"999\"}}"})
        {
            try { GestureProfile.Parse(invalid); throw new Exception("Invalid gesture mapping accepted"); }
            catch(InvalidDataException) {}
        }
        p.VolumeStep=7;
        p.SeekStep=18;
        Intent? Swipe(int count,double x,double y)
        {
            g.Feed(Hand(count:count),0);
            var moved=g.Feed(Hand(1,count,x,y),120);
            var up=g.Feed(Up,175);
            if(moved!=null && up!=null) throw new Exception("Swipe fired twice");
            return moved??up;
        }
        Check(Swipe(2,0,-16) is {Kind:Command.VolumeUp,Value:7} &&
              Swipe(2,0,16) is {Kind:Command.VolumeDown,Value:-7},"two-finger vertical swipes use volume step");
        Check(Swipe(3,-18,0) is {Kind:Command.Seek,Value:-18} &&
              Swipe(3,18,0) is {Kind:Command.Seek,Value:18},"three-finger seek step and direction");
        for(int n=3;n<=4;n++)
        {
            var first=n==3 ? Stroke.ThreeLeft : Stroke.FourLeft;
            var tap=n==3 ? Stroke.ThreeTap : Stroke.FourTap;
            Bind(tap,Command.Mute);
            g.Feed(Hand(count:n),0);
            Check(g.Feed(Hand(count:n-1),70)==null && g.Feed(Up,110)?.Kind==Command.Mute,
                $"{n}-finger tap, staggered lift");
            int i=0;
            foreach(var (x,y) in new[]{(-16,0),(16,0),(0,-16),(0,16)})
            {
                Bind(first+i,Command.NextTab);
                Check(Swipe(n,x,y)?.Kind==Command.NextTab,$"{n} fingers, direction {i}");
                Bind(first+i++,Command.Off);
                Check(Swipe(n,x,y)==null,"disabled direction stays silent");
            }
            Check(Swipe(n,15,14)==null,"diagonal ignored");
        }
        Bind(Stroke.ThreeRight,Command.TaskView);
        g.Feed(Hand(count:3),0);
        g.Feed(Hand(1,3,x:18),100);
        g.Feed(Hand(1,5,x:18),125);
        Check(g.Feed(Up,200)==null,"five fingers supersede pending three-finger action");
        g.Feed(Hand(count:3),0);
        g.Feed(Hand(1,3,x:18),100);
        g.Feed(Hand(1,3,x:18) with {Rejected=1},128);
        Check(g.Feed(Up,180)==null,"palm cancels pending swipe");

        Frame Two(double half) => new([new Finger(0,.5-half,.5),new Finger(1,.5+half,.5)],false,null);
        Bind(Stroke.Close,Command.PrevTab);
        Bind(Stroke.Spread,Command.NextTab);
        g.Feed(Two(.17),0);
        Check(g.Feed(Two(.09),150)?.Kind==Command.PrevTab && g.Feed(Up,180)==null,"two-finger close once");
        g.Feed(Two(.09),0);
        Check(g.Feed(Two(.17),150)?.Kind==Command.NextTab && g.Feed(Up,180)==null,"two-finger spread once");
        Bind(Stroke.PinchWindow,Command.Off);
        g.Feed(Hand(count:3),0);g.Feed(Hand(.6,3),100);
        Check(g.Tick(220)==null && g.Feed(Up,240)==null,"disabled pinch never falls through to tap");
        Bind(Stroke.PinchLift,Command.Toggle);
        Bind(Stroke.PinchHold,Command.CopyWindow);
        g.Feed(Hand(),0);g.Feed(Hand(.6),100);
        Check(g.Feed(Up,150)?.Kind==Command.Toggle,"five finger release remapped");
        g.Feed(Hand(),0);g.Feed(Hand(.6),100);
        Check(g.Tick(700)?.Kind==Command.CopyWindow && g.Feed(Up,710)==null,"five finger hold remapped once");
        Bind(Stroke.HoldSlide,Command.ReverseVolume);
        g.Feed(Hand(count:1),0);
        Check(g.Feed(Hand(1,1,x:12),520) is {Kind:Command.Rotate,Value:<0} && g.Feed(Up,570)==null,
            "reverse volume on hold and slide");
        Bind(Stroke.Twist,Command.ReverseSeek);
        g.Feed(Two(.15),0);
        var rotated=new Frame([new Finger(0,.38,.36),new Finger(1,.62,.64)],false,null);
        Check(g.Feed(rotated,120) is {Kind:Command.PreviewSeek,Value:<0} &&
            g.Feed(Up,150) is {Kind:Command.Seek,Value:<0},"reverse seek twist previews before commit");
        Check(GestureProfile.Actions.Count(a=>PadShortcuts.KeysFor(a.Id).Length>0)==8,"eight explicit navigation shortcuts");
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        try
        {
            p.Save(path);
            Check(GestureProfile.Load(path,out bool damaged).SeekStep==18 && !damaged,"settings survive restart");
            File.WriteAllText(path,"{broken");
            Check(GestureProfile.Load(path,out damaged).Get(Stroke.PinchWindow)==Command.CopyWindow && damaged,
                "damaged profile loads defaults");
        }
        finally {File.Delete(path);}
    }
}
