using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BthBuddy;

/// <summary>在原有扫描线程中串行重试，避免同时向适配器发起两个搜索。</summary>
internal sealed record BluetoothScan(List<BthDevice> Devices, string Error, int Code)
{
    private const int ConnectionLimit = 1238;

    internal static BluetoothScan Read(bool inquiry, int multiplier)
    {
        var devices = BluetoothApi.Enumerate(inquiry, multiplier, out var error, out var code);
        return new(devices, error, code);
    }

    internal static async Task<BluetoothScan> WithRetry(bool inquiry, Func<BluetoothScan> read,
        CancellationToken token, Action<string> log, int delayMs = 1500)
    {
        var first = read();
        if (first.Code != ConnectionLimit) return first;
        log($"BluetoothFindFirstDevice: error=1238, inquiry={inquiry}, fallback={first.Devices.Count}, retry=1");
        await Task.Delay(delayMs, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var retry = read();
        log($"Bluetooth retry: error={retry.Code}, inquiry={inquiry}, devices={retry.Devices.Count}");
        if (retry.Code != ConnectionLimit) return retry;

        var available = retry.Devices.Count > 0 ? retry.Devices : first.Devices;
        var message = inquiry ? "暂时无法搜索新设备，请稍后重试。" : "蓝牙状态暂时无法刷新，请稍后重试。";
        return new(available, message, ConnectionLimit);
    }

    internal bool KeepPrevious => Code == ConnectionLimit && Devices.Count == 0;
    internal bool IsLimited => Code == ConnectionLimit;
}
