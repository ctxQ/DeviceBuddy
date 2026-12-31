using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;

namespace BthBuddy;

// 旧版的备份副本兼作一次性更新进程。它只接收父进程的版本和摘要，目标从运行中的父进程获取。
internal static class UpdateInstaller
{
    private const string AppName = "设备助手.exe";
    private static string Backup(Guid id) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BthBuddy", "Backups",
        GitHubUpdates.Current + "-" + id.ToString("N"));
    private static string Signal(Guid id) => @"Local\DeviceBuddy_Update_" + id.ToString("N");
    internal static string Stage(string target, Guid id) => target + "." + id.ToString("N") + ".tmp";

    internal static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void BackupData(string settings, string wallpapers, string backup)
    {
        Directory.CreateDirectory(backup);
        if (File.Exists(settings)) CopyVerified(settings, Path.Combine(backup, "settings.ini"));
        var gestures = Path.Combine(Path.GetDirectoryName(settings), "gestures.json");
        if (File.Exists(gestures)) CopyVerified(gestures, Path.Combine(backup, "gestures.json"));
        if (!Directory.Exists(wallpapers)) return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(wallpapers, "*", options))
        {
            var copy = Path.Combine(backup, "Wallpapers", Path.GetRelativePath(wallpapers, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            CopyVerified(file, copy);
        }
    }

    private static void CopyVerified(string source, string copy)
    {
        File.Copy(source, copy);
        if (Hash(source) != Hash(copy)) throw new IOException("Backup mismatch");
    }

    internal static void Prepare(Guid id, Version version, string hash)
    {
        var target = Startup.ExePath;
        GitHubUpdates.VerifyFile(target, GitHubUpdates.Current);
        string folder = Backup(id);
        BackupData(Settings.FilePath, WallpaperStore.DefaultFolder, folder);
        string helper = Path.Combine(folder, AppName);
        CopyVerified(target, helper);
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, Signal(id), out bool created);
        if (!created) throw new IOException();
        using var parent = Process.GetCurrentProcess();
        using var child = Process.Start(new ProcessStartInfo(helper, "--apply-update")
        {
            UseShellExecute = false, WorkingDirectory = folder, RedirectStandardInput = true, CreateNoWindow = true
        });
        child.StandardInput.WriteLine($"{parent.Id}|{parent.StartTime.ToFileTimeUtc()}|{id:N}|{version}|{hash}");
        child.StandardInput.Flush();
        if (!ready.WaitOne(TimeSpan.FromSeconds(25)) || child.HasExited) throw new IOException("Helper failed");
        child.StandardInput.WriteLine("commit");
        child.StandardInput.Flush();
    }

    internal static void RunHelper()
    {
        try
        {
            if (!Console.IsInputRedirected || Console.ReadLine()?.Split('|') is not
                [var pid, var started, var nonce, var requested, var hash]) return;
            var id = Guid.ParseExact(nonce, "N");
            var version = Version.Parse(requested);
            if (version <= GitHubUpdates.Current || version.Build < 0 || version.Revision >= 0 ||
                !string.Equals(Startup.ExePath, Path.Combine(Backup(id), AppName), StringComparison.OrdinalIgnoreCase))
                return;
            using var parent = Process.GetProcessById(int.Parse(pid));
            if (parent.StartTime.ToFileTimeUtc() != long.Parse(started) || parent.Id == Environment.ProcessId) return;
            string target = parent.MainModule.FileName;
            string staged = Stage(target, id);
            var original = Hash(Startup.ExePath);
            if (Hash(target) != original || Hash(staged) != hash) return;
            GitHubUpdates.VerifyFile(staged, version);
            using (var ready = EventWaitHandle.OpenExisting(Signal(id))) ready.Set();
            if (Console.ReadLine() != "commit") return;
            if (!parent.WaitForExit(30000))
            {
                File.Delete(staged);
                throw new IOException("Parent still active");
            }
            try
            {
                ReplaceAndTest(target, staged, original, hash, () => LaunchAndConfirm(target));
                RefreshInstalledVersion(target, version);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
                if (File.Exists(target) && Hash(target) == original)
                    Process.Start(new ProcessStartInfo(target, "--update-failed") { UseShellExecute = false })?.Dispose();
                else throw;
            }
            finally { File.Delete(staged); }
        }
        catch (Exception ex) { Program.LogError(ex); }
    }

    internal static void ReplaceAndTest(string target, string staged, string original, string candidate, Func<bool> test)
    {
        // 同目录替换，便携版可以位于其他磁盘。直到新实例就绪才移除回滚副本。
        if (Hash(target) != original || Hash(staged) != candidate) throw new InvalidDataException();
        var previous = staged + ".previous";
        File.Replace(staged, target, previous);
        try
        {
            if (Hash(target) != candidate || Hash(previous) != original || !test())
                throw new IOException("Startup check failed");
        }
        catch
        {
            if (Hash(previous) == original && Hash(target) == candidate)
                File.Replace(previous, target, staged);
            throw;
        }
        try { File.Delete(previous); }
        catch (Exception ex) { Program.LogError(ex); }
    }

    private static bool LaunchAndConfirm(string target)
    {
        var id = Guid.NewGuid();
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, Signal(id));
        using var app = Process.Start(new ProcessStartInfo(target, "--updated " + id.ToString("N"))
            { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target) });
        var clock = Stopwatch.StartNew();
        while (!app.HasExited && clock.Elapsed < TimeSpan.FromSeconds(45))
            if (ready.WaitOne(200) && !app.WaitForExit(1500)) return true;
        if (!app.HasExited)
        {
            app.Kill();
            app.WaitForExit(5000);
        }
        return false;
    }

    internal static void Confirm(string[] args)
    {
        if (args is ["--update-failed"])
            YolingOS.Avalonia.NoticeIsland.Desktop.Show("更新未完成，已恢复之前的版本。", YolingOS.Avalonia.ToastKind.Warning, 8000);
        if (args is ["--updated", var nonce] && Guid.TryParseExact(nonce, "N", out var id) &&
            EventWaitHandle.TryOpenExisting(Signal(id), out var ready))
        {
            using (ready) ready.Set();
            YolingOS.Avalonia.NoticeIsland.Desktop.Show($"设备助手已更新至 {GitHubUpdates.Current}", YolingOS.Avalonia.ToastKind.Info);
        }
    }

    private static void RefreshInstalledVersion(string target, Version version)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{BBC673A7-E055-45C9-A10C-53B090630390}_is1", true);
            if (key?.GetValue("InstallLocation") is string folder &&
                string.Equals(Path.Combine(folder, AppName), target, StringComparison.OrdinalIgnoreCase))
                key.SetValue("DisplayVersion", version.ToString());
        }
        catch (Exception ex) { Program.LogError(ex); }
    }
}
