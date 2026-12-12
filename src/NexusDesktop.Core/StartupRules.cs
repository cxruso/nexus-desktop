namespace NexusDesktop.Core;

/// <summary>
/// Start with Windows (D48, D69): the per-user Run entry's command line, and how to read the entry back. Kept free of
/// the registry so it can be tested; NexusDesktop.Windows.StartupEntry does the reading and writing.
/// </summary>
public static class StartupRules
{
    /// <summary>The value name, under HKCU\Software\Microsoft\Windows\CurrentVersion\Run and Task Manager's list.</summary>
    public const string ValueName = "NexusDesktop";

    /// <summary>Marks a start by Windows in the log; it changes nothing else.</summary>
    public const string Argument = "--autostart";

    public static string Command(string exePath) => $"\"{exePath}\" {Argument}";

    /// <summary>Whether a Run value starts this exe (quoted or not, any case, any arguments).</summary>
    public static bool PointsTo(string? runValue, string exePath)
    {
        if (string.IsNullOrWhiteSpace(runValue)) return false;
        var v = runValue.Trim();
        string target;
        if (v.StartsWith('"'))
        {
            int end = v.IndexOf('"', 1);
            if (end < 0) return false;
            target = v.Substring(1, end - 1);
        }
        else
        {
            int exe = v.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            target = exe < 0 ? v : v.Substring(0, exe + 4);
        }
        try { return string.Equals(Path.GetFullPath(target), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>
    /// Task Manager's on/off switch for the entry (Explorer\StartupApproved\Run, a binary value): an odd first byte
    /// means the user switched it off there. No value means on.
    /// </summary>
    public static bool ApprovedAllowsStart(byte[]? approved) => approved == null || approved.Length == 0 || (approved[0] & 1) == 0;

    // ---- D80: a Task Scheduler task at sign-in instead of the Run value. Explorer held Run entries back 46 s after
    // sign-in (D79); a sign-in task starts a few seconds after it. Per-user, no admin rights (checked by experiment).

    /// <summary>The task's name, in Task Scheduler's root folder.</summary>
    public const string TaskName = "NexusDesktop";

    /// <summary>Seconds after sign-in: Explorer is up by then (it was within a second, D79); the room also waits for it.</summary>
    public const int TaskDelaySeconds = 5;

    /// <summary>
    /// The task: at this user's sign-in, only while they are signed in, without elevation. Normal priority (a task's
    /// default, 7, is below normal), no time limit (the default stops a task after 3 days), and it starts on battery
    /// too (the default does not; the user's laptop). One instance: a second start is ignored.
    /// </summary>
    public static string TaskXml(string exePath, string userId)
    {
        string X(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        var dir = Path.GetDirectoryName(exePath) ?? "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts the Nexus Desktop room at sign-in. Switched from its tray menu ("Start with Windows").</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{X(userId)}</UserId><Delay>PT{TaskDelaySeconds}S</Delay></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{X(userId)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{X(exePath)}</Command><Arguments>{Argument}</Arguments><WorkingDirectory>{X(dir)}</WorkingDirectory></Exec></Actions>
            </Task>
            """;
    }

    /// <summary>
    /// Whether a task (as `schtasks /Query /XML` gives it) starts this exe and is switched on: the task itself (the
    /// user can disable it in Task Scheduler) and its sign-in trigger.
    /// </summary>
    public static bool TaskStarts(string? taskXml, string exePath)
    {
        if (string.IsNullOrWhiteSpace(taskXml)) return false;
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(taskXml);
            System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            bool On(System.Xml.Linq.XElement? parent) => !string.Equals(parent?.Element(ns + "Enabled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            var root = doc.Root;
            if (root == null || !On(root.Element(ns + "Settings"))) return false;
            if (!root.Descendants(ns + "LogonTrigger").Any(On)) return false;
            return root.Descendants(ns + "Exec").Select(e => e.Element(ns + "Command")?.Value)
                .Any(c => PointsTo(c == null ? null : $"\"{c.Trim().Trim('"')}\"", exePath));
        }
        catch (System.Xml.XmlException) { return false; }
    }
}
