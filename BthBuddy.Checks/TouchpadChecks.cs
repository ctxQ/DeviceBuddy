using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using PulsePad;
using DeviceBuddy.Touchpad;

internal static partial class Checks
{
    private sealed class PreviewHost : IPadHost
    {
        public bool Initialized;
        public string Error;
        public void Ready() => Initialized=true;
        public void Failed(string message) => Error=message;
        public void Changed(bool running,bool system,bool shortcut)
        {
            if (running || system || shortcut) Error="Preview changed system state";
        }
        public void Notify(string message) { }
    }

    // Use the exact assembly loaded by DeviceBuddy. No global hotkey, routing
    // transition, real foreground window capture or system clipboard access.
    private static int CheckPadPanel(string image)
    {
        using var owned = new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\PulsePad.RemoteWindow.v11");
        using (var service = new TouchpadService())
        {
            using var warned = new ManualResetEventSlim(false);
            service.Notification += _ => warned.Set();
            service.SetEnabled(true);
            Check(warned.Wait(4000) && service.State==TouchpadState.Off,"standalone and integrated pad cannot run together");
        }
        int result=1;
        var d=Dispatcher.CurrentDispatcher;
        var host=new PreviewHost();
        using var temp=new TemporaryWallpapers();
        string profile=temp.FileName("gestures.json");
        var panel=new MainWindow { TestProfile=profile, Host=host, TrialOnly=true, ShowActivated=false,ShowInTaskbar=false,Opacity=0 };
        d.InvokeAsync(async () =>
        {
            try
            {
                var started=Stopwatch.StartNew();
                while (!host.Initialized && host.Error==null && started.ElapsedMilliseconds<16000) await Task.Delay(80);
                Check(host.Initialized && host.Error==null && !panel.Remote && !panel.SystemMode && !panel.ReceivingBackground,
                    "hosted preview starts without taking control "+host.Error+" "+panel.StartupStage);
                string status=await panel.Web.ExecuteScriptAsync("state.hosted && document.querySelector('.brand span').textContent==='DeviceBuddy' && $('capture-state').textContent.includes('后台')");
                Check(status=="true","DeviceBuddy brand and controls are loaded from the library");
                async Task<string> Js(string js)=>await panel.Web.ExecuteScriptAsync(js);
                async Task Until(string expression)
                {
                    for(int i=0;i<50;i++)
                    {
                        if(await Js(expression)=="true")return;
                        await Task.Delay(60);
                    }
                    throw new Exception("Timed out waiting for "+expression);
                }
                await Js("$('gestures').click()");
                await Until("popup.open && catalog.gestures.length===24");
                await Js("showBindings(2)");
                Check(await Js("!!$('map-PairDown') && !$('map-Twist').querySelector('option[value=CopyWindow]')")=="true",
                    "all directions, no continuous capture binding");
                await Task.Delay(300);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(image)));
                await using(var shot=File.Create(Path.ChangeExtension(image,"settings.png")))
                    await panel.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,shot);
                await Js("const left=$('map-PairLeft');left.value='CopyScreen';left.onchange();$('bind-cancel').click()");
                await Task.Delay(100);
                Check(!File.Exists(profile),"cancel without saving");
                await Js("$('gestures').click();showBindings(4);const four=$('map-FourTap');four.value='TaskView';four.onchange();showBindings(6);$('seek-step').value=25;$('seek-step').oninput();$('bind-save').click()");
                await Until("!popup.open && catalog.profile.SeekStep===25");
                var saved=GestureProfile.Load(profile,out var damaged);
                Check(!damaged && saved.Get(Stroke.FourTap)==Command.TaskView && saved.Get(Stroke.PairLeft)==Command.Previous &&
                      saved.SeekStep==25,"isolated editor persists only committed choices and step sizes");
                await Js("$('gestures').click();$('bind-defaults').click();$('bind-save').click()");
                await Until("!popup.open && catalog.profile.SeekStep===10");
                Check(GestureProfile.Load(profile,out damaged).Get(Stroke.FourTap)==Command.Off,"restore all defaults");
                Console.WriteLine("PASS  24 gesture editor, cancel, mapping, persistence and reset");
                await Js("toast('');pad.play()");
                await Task.Delay(1050);
                await Until("pad.live.size===5 && pad.paths.length>=5 && !state.system && !state.remote");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(image)));
                await using var output=File.Create(image);
                await panel.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
                Check(!panel.SystemMode && !panel.Remote && !panel.ReceivingBackground,"five-finger light demo is isolated");
                Console.WriteLine("PASS  embedded touchpad window, asset loading, inactive startup, light demo and single owner");
                result=0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { panel.CloseFromHost(); d.InvokeShutdown(); }
        });
        panel.Show();
        Dispatcher.Run();
        return result;
    }
}
