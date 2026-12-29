using BthBuddy;
using YolingOS.Avalonia;
using System.Diagnostics;
using Avalonia.Controls;

internal static partial class Checks
{
    // 实际运行计时器，模拟弹出系统配对窗口时消息循环仍在处理其他通知。
    private static int VerifyNewDeviceTimeout()
    {
        var host = new IslandHost();
        Layout(host, 640);
        var queue = host.Notices;
        var notices = new DeviceNotices(queue, Preview.Battery);
        var baseline = queue.Show("仍在显示的消息", lifetimeMs: 0);
        int accidentalPairs = 0;
        string Unexpected(BthDevice device, IntPtr owner) { ++accidentalPairs; return null; }
        BthDevice Device(ulong id, bool ble = false)
        {
            var d = Preview.Device("样本 " + id, DeviceKind.Mouse, id);
            d.Remembered = d.Authenticated = false;
            d.IsLe = ble;
            return d;
        }

        var later = notices.ShowNewDevice(Device(1), Unexpected);
        Layout(host, 640);
        Click(Find<Button>(later.Content).Single(b => b.Content is "稍后"));
        Check(!later.IsAlive && baseline.IsActive, "Later dismisses immediately");
        var replaced = notices.ShowNewDevice(Device(2), Unexpected);
        var compacted = notices.ShowNewDevice(Device(2, true), Unexpected);
        Check(!replaced.IsAlive && compacted.IsActive, "replacement closes previous timer owner");
        var plain = notices.ShowNewDevice(Device(3), Unexpected);
        var elapsed = Stopwatch.StartNew();
        var second = new IslandHost();
        var window = new Window { Classes = { "yoling" }, Width = 640, Height = 440, Content = second };
        window.Show();
        var other = new DeviceNotices(second.Notices, Preview.Battery);
        int attempts = 0;
        bool survivedModal = false;
        NoticeCard pairing = null;
        pairing = other.ShowNewDevice(Device(4), (_, _) =>
        {
            attempts++;
            Wait(2200);
            survivedModal = pairing.IsActive;
            return "请重新配对";
        });
        Pump();
        var button = Find<Button>(pairing.Content).Single(b => b.Content is "配对连接");
        long expiredAt = 0;
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            if (plain.IsAlive) return;
            expiredAt = elapsed.ElapsedMilliseconds;
            timer.Stop();
        };
        timer.Start();
        Wait(8500);
        Check(plain.IsActive && compacted.IsAlive && pairing.IsActive, "all prompts stay available before expiry");
        Click(button);
        Until(() => survivedModal && button.IsEnabled && expiredAt > 0, "modal survived original deadline", 3500);
        var retry = Stopwatch.StartNew();
        Check(expiredAt >= 9900 && expiredAt < 10900, $"unexpected timeout {expiredAt} ms");
        Check(!plain.IsAlive && !compacted.IsAlive && queue.Count == 1 && baseline.IsActive,
            "active and collapsed prompts expire independently, previous message returns");
        Check(attempts == 1 && button.Content is "重试" && pairing.IsActive, "retry offered after failure");
        Wait(9100);
        Check(pairing.IsActive, "retry has a fresh deadline");
        Until(() => !pairing.IsAlive, "retry closes without another action", 2300);
        Check(attempts == 1 && accidentalPairs == 0 && second.Notices.Count == 0, "expiry never pairs or retries");
        Check(retry.ElapsedMilliseconds >= 9800 && retry.ElapsedMilliseconds < 11200, "retry lasts ten seconds");
        baseline.Close();
        window.Close();
        Console.WriteLine($"PASS  {_checks} timeout checks. Normal={expiredAt} ms, retry={retry.ElapsedMilliseconds} ms.");
        return 0;
    }
}
