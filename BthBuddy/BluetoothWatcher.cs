using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace BthBuddy
{
    /// <summary>
    /// 后台扫描调度：定时发起 inquiry，做状态 diff，把结果派发回 UI 线程。
    /// inquiry 会阻塞 6~8 秒，必须放在后台线程，否则界面会卡死。
    /// </summary>
    internal sealed class BluetoothWatcher
    {
        private readonly Dispatcher _dispatcher;
        private readonly HashSet<string> _promptedNew = new HashSet<string>();
        private readonly Dictionary<string, bool> _prevConnected = new Dictionary<string, bool>();

        private CancellationTokenSource _cts;
        private bool _firstScanDone;
        private List<BthDevice> _previous = new();
        private long _nextLimitWarning;
        private volatile bool _forceScan;

        public BluetoothWatcher(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            // 轻量刷新（不做 inquiry）只要 0.1~0.2 秒，可以勤一点。
            // 用户手动断开再连通常几秒内完成，间隔太长会把这次变化整个漏掉。
            // 经典 HID（键盘鼠标）在 WinRT 的 AEP 里根本不标 IsConnected，
            // 拿不到事件，只能靠这条轮询兜底 —— 所以 2 秒一次，把盲窗压到最小。
            ScanIntervalSeconds = 2;
            DeepEveryTicks = 15;        // 每 15 次轻量刷新做一次真正的 inquiry（30s）
            AutoScan = true;
            TimeoutMultiplier = 6; // 6 * 1.28s ≈ 7.7s
        }

        public int ScanIntervalSeconds { get; set; }
        public int DeepEveryTicks { get; set; }
        public int TimeoutMultiplier { get; set; }
        public volatile bool AutoScan;

        public string RadioName { get; private set; }
        public string LastError { get; private set; }
        public bool SuppressWarning { get; private set; }
        public DateTime LastScanTime { get; private set; }

        /// <summary>设备列表更新（UI 线程）。</summary>
        public event Action<List<BthDevice>> DevicesChanged;

        /// <summary>发现未配对的新设备（UI 线程）。</summary>
        public event Action<BthDevice> NewDeviceFound;

        /// <summary>首次扫描发现已配对设备（UI 线程）。</summary>
        public event Action<List<BthDevice>> RememberedFound;

        /// <summary>已配对设备从断开变为已连接（UI 线程）。</summary>
        public event Action<BthDevice> DeviceConnected;

        /// <summary>扫描开始/结束（UI 线程）。</summary>
        public event Action<bool> ScanningChanged;
        public event Action ScanFailed;

        public void Start()
        {
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            Task.Run(() => Loop(token));
        }

        public void Stop()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _cts = null;
            }
        }

        public void ScanNow()
        {
            _forceScan = true;
        }

        private async Task Loop(CancellationToken token)
        {
            try { RadioName = BluetoothApi.GetRadioName(); }
            catch (Exception ex) { Program.LogError(ex); }
            long nextInquiry = 0;

            while (!token.IsCancellationRequested)
            {
                // 轻量刷新（inquiry=false）只要 0.1 秒，可以勤一点；真正的蓝牙搜索
                // 要 7 秒以上，必须稀疏。用户手动"立即扫描"时无条件做深度。
                bool deep = _forceScan || (AutoScan && Environment.TickCount64 >= nextInquiry);
                if (deep)
                {
                    _forceScan = false;
                    nextInquiry = Environment.TickCount64 +
                        1000L * Math.Max(1, ScanIntervalSeconds) * Math.Max(1, DeepEveryTicks);
                }

                try
                {
                    if (deep) RaiseScanning(true);

                    var scan = await BluetoothScan.WithRetry(deep,
                        () => BluetoothScan.Read(deep, TimeoutMultiplier), token, Program.LogDiagnostic);
                    if (!token.IsCancellationRequested) Apply(scan, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    Program.LogError(ex);
                    if (!token.IsCancellationRequested)
                        _dispatcher.Post(() =>
                        {
                            if (token.IsCancellationRequested) return;
                            LastError = "蓝牙扫描失败，请稍后重试。";
                            ScanFailed?.Invoke();
                        });
                }
                finally
                {
                    if (deep && !token.IsCancellationRequested) RaiseScanning(false);
                }

                // 下限给 1 秒：轻量刷新本身只要 0.1~0.2 秒，没必要硬卡 3 秒
                int wait = Math.Max(1, ScanIntervalSeconds);
                for (int i = 0; i < wait * 4 && !token.IsCancellationRequested; i++)
                {
                    if (_forceScan) break;
                    try { await Task.Delay(250, token); }
                    catch (TaskCanceledException) { return; }
                }
            }
        }

        private void RaiseScanning(bool scanning)
        {
            _dispatcher.Post(new Action(() =>
            {
                Action<bool> h = ScanningChanged;
                if (h != null) h(scanning);
            }));
        }

        private void Apply(BluetoothScan scan, CancellationToken token)
        {
            _dispatcher.Post(new Action(() =>
            {
                if (token.IsCancellationRequested) return;
                var list = scan.KeepPrevious ? _previous : scan.Devices;
                if (!scan.KeepPrevious) _previous = list;
                LastError = scan.Error;
                LastScanTime = DateTime.Now;
                // 轻量轮询成功不能证明附近设备搜索已恢复。限制相同警告的弹出频率。
                SuppressWarning = scan.IsLimited && Environment.TickCount64 < _nextLimitWarning;
                if (scan.IsLimited && !SuppressWarning && _firstScanDone)
                    _nextLimitWarning = Environment.TickCount64 + 300000;
                Action<List<BthDevice>> changed = DevicesChanged;
                if (changed != null) changed(list);
                if (scan.KeepPrevious) return;

                // 首次扫描：把已配对设备汇总汇报一次
                if (!_firstScanDone)
                {
                    _firstScanDone = true;
                    List<BthDevice> remembered = list.Where(d => d.Remembered).ToList();
                    if (remembered.Count > 0)
                    {
                        Action<List<BthDevice>> h = RememberedFound;
                        if (h != null) h(remembered);
                        foreach (BthDevice d in remembered) _promptedNew.Add(d.Key);
                    }
                }

                foreach (BthDevice d in list)
                {
                    bool was;
                    if (_prevConnected.TryGetValue(d.Key, out was))
                    {
                        if (d.Connected && !was)
                        {
                            Action<BthDevice> h = DeviceConnected;
                            if (h != null) h(d);
                        }
                    }
                    _prevConnected[d.Key] = d.Connected;

                    // 未配对的新设备：会话内只提示一次
                    if (!d.Remembered && !_promptedNew.Contains(d.Key))
                    {
                        _promptedNew.Add(d.Key);
                        Action<BthDevice> h = NewDeviceFound;
                        if (h != null) h(d);
                    }
                }
            }));
        }
    }
}
