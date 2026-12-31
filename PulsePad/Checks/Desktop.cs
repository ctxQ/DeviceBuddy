using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using PulsePad;

internal static partial class Program
{
    static partial void OtherChecks(string[] args)
    {
        CheckBindings();
        CheckRouting();
        CheckPinch();
        CheckThreePinch();
        CheckBox();
        Check(Audio.Step(99,5)==100 && Audio.Step(2,-8)==0 && Audio.Step(50,-30)==20, "volume bounds");
        if (!args.Contains("--desktop") && !args.Contains("--pad-trial")) return;
        var app=new Application();
        var window=new MainWindow {TrialOnly=true,ShowActivated=false,ShowInTaskbar=false,Opacity=0,WindowStartupLocation=WindowStartupLocation.Manual,Left=10,Top=10};
        app.Dispatcher.InvokeAsync(async ()=>{
            try
            {
                for (int i=0;i<96 && !window.Ready;i++) await Task.Delay(125);
                Console.WriteLine(window.StartupStage);
                if (!window.Ready)
                {
                    if (window.Web.CoreWebView2!=null)
                        Console.WriteLine(await window.Web.ExecuteScriptAsync("[location.href.slice(0,32),document.body?.innerText.slice(0,140),document.scripts.length,document.querySelectorAll('#indicators i').length,!!window.chrome?.webview]"));
                    throw new InvalidOperationException(window.Fallback.Text);
                }
                Check(window.PadReady,"Win32 registered and device descriptor discovered");
                Check(!window.SystemMode && !window.Remote && !window.ReceivingBackground, "startup in preview without cursor capture");
                async Task<string> Field(string id)=>JsonSerializer.Deserialize<string>(await window.Web.ExecuteScriptAsync($"document.getElementById('pp-{id}').innerText"))??"";
                Console.WriteLine("Preview value " + await Field("value"));
                await Task.Delay(450);
                Check(await Field("value")=="42","default simulated volume");
                if(args.Contains("--pad-trial"))
                {
                    await Trial(window,Field);
                    return;
                }
                string? previewPath=args.Length>1 && !args[1].StartsWith("--") ? args[1] : null;
                await CheckLight(window,previewPath);
                CheckOverlay(previewPath);
                if(args.Contains("--window-test")) await CheckWindowShot();
                await CheckShotFeedback(previewPath,args.Contains("--window-test"));
                window.Apply(new(Command.Rotate,Math.Tau));
                await Task.Delay(150);
                Check(await Field("value")=="72","desktop preview clockwise");
                window.Apply(new(Command.Rotate,-Math.Tau));
                await Task.Delay(150);
                Check(await Field("value")=="42","desktop preview counterclockwise");
                var before=await Field("title");
                window.Apply(new(Command.Next));
                await Task.Delay(180);
                Check(await Field("title")!=before,"desktop simulated transport");
                using var audio=new Audio();
                Check(audio.Read() && audio.Level is >= 0 and <=100,"Windows endpoint volume query (read only)");
                await new Media().Poll();
                Console.WriteLine("PASS  media polling completed, no playback commands");
            }
            catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
            finally{window.Close();}
        },DispatcherPriority.ApplicationIdle);
        app.Run(window);
    }
}
