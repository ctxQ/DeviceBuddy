using Microsoft.Web.WebView2.Core;
using PulsePad;
using System.IO;

internal static partial class Program
{
    static async Task CheckLight(MainWindow window,string? image)
    {
        async Task<string> Js(string code)=>await window.Web.ExecuteScriptAsync(code);
        async Task Test(string expr, string message)
        {
            string result=await Js(expr);
            Check(result=="true",message+" ["+result+"]");
        }
        async Task Capture(string suffix)
        {
            if(image==null) return;
            var filename=Path.Combine(Path.GetDirectoryName(image)!,Path.GetFileNameWithoutExtension(image)+suffix+".png");
            await using var stream=File.Create(filename);
            await window.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
        }
        await Test("Math.abs($('light').clientWidth/$('light').clientHeight - state.ratio)<0.004","physical aspect ratio");
        await Capture("-idle");
        await Js("$('demo').click()");
        await Task.Delay(1190);
        await Capture("");
        Console.WriteLine(await Js("[pad.live.size,pad.paths.length,pad.width,pad.height,$('pp-status').textContent,!!pad.demo]"));
        await Test("!!pad.demo && !state.system && !state.remote","demo is isolated from real media");
        await Js("pad.clear()");
        long t=0;
        void Push(bool click, params Finger[] fingers)
        {
            t=Math.Max(t+12,Environment.TickCount64);
            window.ShowContacts(new Frame(fingers,click,null),t);
        }
        Push(false,new Finger(0,.25,.32),new Finger(1,.70,.36),new Finger(2,.8,.7),new Finger(3,.56,.87),new Finger(4,.34,.68));
        await Task.Delay(90);
        await Test("pad.live.size===5 && (new Set([...pad.live.values()].map(t=>t.slot))).size===5","five native contacts, five distinct light colors");
        await Test("document.querySelectorAll('#indicators .on').length===5","all fingertip indicators");
        await Capture("-five");
        Push(false,new Finger(0,.4,.35),new Finger(1,.57,.36));
        Push(false,new Finger(0,.6,.35),new Finger(1,.38,.36));
        await Task.Delay(70);
        await Test("pad.live.get(0).head.x>pad.live.get(1).head.x && pad.live.get(0).slot===0 && pad.live.get(1).slot===1","IDs follow crossing fingers");
        Push(false);Push(false,new Finger(0,.83,.84));
        Push(true,new Finger(0,.83,.84));
        await Task.Delay(75);
        await Test("pad.live.size===1 && pad.live.get(0).points.length===1 && pad.waves.some(w=>w.kind==='click') && $('surface').classList.contains('pressed')","reused contact ID starts new stroke and physical click rings");
        Push(false);
        await Task.Delay(55);
        await Test("pad.live.size===0 && pad.waves.some(w=>w.kind==='tap') && !$('surface').classList.contains('pressed')","tap release and ring");
        await Task.Delay(1600);
        await Test("pad.paths.length===0 && pad.waves.length===0 && !pad.frame && pad.ctx.getImageData(0,0,pad.canvas.width,pad.canvas.height).data.every(v=>v===0)","fully transparent after decay and drawing loop stops");
        await Test("$('pp-value').textContent==='42' && !preview.playing && !state.system","visual-only activity leaves playback alone");
        await Js("$('focus-view').click()");
        await Task.Delay(100);
        await Test("Math.abs($('light').clientWidth/$('light').clientHeight-state.ratio)<.004 && getComputedStyle(document.querySelector('header')).display==='none'","minimal view maintains aspect ratio");
        await Js("$('focus-view').click(); $('settings').click()");
        await Task.Delay(200);
        await Capture("-settings");
        await Js("$('close').click()");
    }
}
