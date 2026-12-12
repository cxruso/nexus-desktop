using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using NexusDesktop.Core;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Windows.Desktop;

/// <summary>
/// Start with Windows. D80: a Task Scheduler task at the user's sign-in (StartupRules.TaskXml), created and deleted
/// with Windows' own schtasks.exe; per-user, no admin rights. It replaced D69's value under HKCU\...\Run, which
/// Explorer held back 46 s after sign-in (D79): an old Run value for this exe is moved over to the task.
/// </summary>
public static class StartupEntry
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>On when the sign-in task starts this exe and is switched on.</summary>
    public static bool IsEnabled(string exePath) => StartupRules.TaskStarts(QueryTask(), exePath);

    public static void Enable(string exePath)
    {
        var user = WindowsIdentity.GetCurrent().Name;
        var file = Path.Combine(Path.GetTempPath(), $"nexusdesktop-task-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(file, StartupRules.TaskXml(exePath, user), Encoding.Unicode);   // schtasks wants UTF-16
            var (code, output) = Schtasks("/Create", "/TN", StartupRules.TaskName, "/XML", file, "/F");
            if (code != 0) throw new InvalidOperationException($"Task Scheduler refused the task: {output.Trim()}");
        }
        finally { try { File.Delete(file); } catch { } }
        RemoveRunValue();   // the old way (D69), so the room is not started twice
    }

    public static void Disable()
    {
        if (QueryTask() != null)
        {
            var (code, output) = Schtasks("/Delete", "/TN", StartupRules.TaskName, "/F");
            if (code != 0) throw new InvalidOperationException($"Task Scheduler did not delete the task: {output.Trim()}");
        }
        RemoveRunValue();
    }

    /// <summary>
    /// At start: a Run value (D69) that starts this exe becomes the sign-in task. Only when the value is switched on
    /// (Task Manager can switch it off), so an "off" stays off. Returns what was done, for the log, or null.
    /// </summary>
    public static string MigrateFromRunValue(string exePath)
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (!StartupRules.PointsTo(run?.GetValue(StartupRules.ValueName) as string, exePath)) return null;
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        if (!StartupRules.ApprovedAllowsStart(approved?.GetValue(StartupRules.ValueName) as byte[])) return null;
        try { Enable(exePath); return "start with Windows moved to a sign-in task (was a Run value)"; }
        catch (Exception ex) { Log.Warn($"start with Windows: could not move to a sign-in task ({ex.Message}); the Run value stays"); return null; }
    }

    /// <summary>The entry as Windows has it, for the log and the dev command.</summary>
    public static string Describe()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        var value = run?.GetValue(StartupRules.ValueName) as string;
        var task = QueryTask();
        var state = task == null ? "none" : StartupRules.TaskStarts(task, Environment.ProcessPath ?? "") ? "on" : "present (off, or another exe)";
        return $"task={state}; run value={(value ?? "none")}";
    }

    /// <summary>The task's definition, or null if there is none.</summary>
    static string QueryTask()
    {
        var (code, output) = Schtasks("/Query", "/TN", StartupRules.TaskName, "/XML");
        return code == 0 ? output : null;
    }

    static void RemoveRunValue()
    {
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
            run?.DeleteValue(StartupRules.ValueName, throwOnMissingValue: false);
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(StartupRules.ValueName, throwOnMissingValue: false);   // Task Manager's record for it
    }

    static (int code, string output) Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch { } return (-1, "schtasks did not answer within 10 s"); }
        return (p.ExitCode, stdout.Result + stderr.Result);
    }
}
