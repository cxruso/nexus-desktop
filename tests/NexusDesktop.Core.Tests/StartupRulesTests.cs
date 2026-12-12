using NexusDesktop.Core;
using Xunit;

namespace NexusDesktop.Core.Tests;

public class StartupRulesTests
{
    const string Exe = @"C:\NexusDesktop\NexusDesktop.exe";

    [Fact]
    public void Command_quotes_the_exe_and_marks_the_start()
    {
        Assert.Equal("\"C:\\NexusDesktop\\NexusDesktop.exe\" --autostart", StartupRules.Command(Exe));
        Assert.True(StartupRules.PointsTo(StartupRules.Command(Exe), Exe));
    }

    [Theory]
    [InlineData("\"C:\\NexusDesktop\\NexusDesktop.exe\" --autostart", true)]
    [InlineData("\"c:\\nexusdesktop\\NEXUSDESKTOP.EXE\"", true)]
    [InlineData("C:\\NexusDesktop\\NexusDesktop.exe --autostart", true)]
    [InlineData("  \"C:\\NexusDesktop\\NexusDesktop.exe\"  ", true)]
    [InlineData("\"C:\\Other\\NexusDesktop.exe\" --autostart", false)]       // another copy: not this one's entry
    [InlineData("\"C:\\NexusDesktop\\NexusDesktop.exe --autostart", false)] // broken quoting
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Run_value_is_recognised_only_for_this_exe(string? value, bool expected)
        => Assert.Equal(expected, StartupRules.PointsTo(value, Exe));

    [Fact]
    public void Task_manager_off_is_an_odd_first_byte_and_no_value_means_on()
    {
        Assert.True(StartupRules.ApprovedAllowsStart(null));
        Assert.True(StartupRules.ApprovedAllowsStart(Array.Empty<byte>()));
        Assert.True(StartupRules.ApprovedAllowsStart(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
        Assert.True(StartupRules.ApprovedAllowsStart(new byte[] { 6, 0, 0, 0 }));
        Assert.False(StartupRules.ApprovedAllowsStart(new byte[] { 3, 0, 0, 0, 0x5a, 0x1b, 0, 0, 0, 0, 0, 0 }));
    }

    // D80: the sign-in task
    [Fact]
    public void The_task_starts_this_exe_at_this_users_sign_in_with_safe_settings()
    {
        var xml = StartupRules.TaskXml(Exe, @"PC\user & co");
        Assert.True(StartupRules.TaskStarts(xml, Exe));
        Assert.False(StartupRules.TaskStarts(xml, @"C:\Other\NexusDesktop.exe"));
        Assert.Contains(@"<UserId>PC\user &amp; co</UserId>", xml);                  // escaped
        Assert.Contains("<Arguments>--autostart</Arguments>", xml);
        Assert.Contains(@"<WorkingDirectory>C:\NexusDesktop</WorkingDirectory>", xml);
        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml);                 // never elevated
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);       // not stopped after 3 days
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
        Assert.Contains("<Priority>4</Priority>", xml);                              // normal, not the default below normal
        Assert.Contains($"<Delay>PT{StartupRules.TaskDelaySeconds}S</Delay>", xml);
    }

    [Fact]
    public void A_task_switched_off_in_task_scheduler_does_not_count()
    {
        var xml = StartupRules.TaskXml(Exe, @"PC\user");
        Assert.False(StartupRules.TaskStarts(xml.Replace("<Priority>4</Priority>", "<Priority>4</Priority><Enabled>false</Enabled>"), Exe));
        Assert.False(StartupRules.TaskStarts(xml.Replace("<LogonTrigger><Enabled>true</Enabled>", "<LogonTrigger><Enabled>false</Enabled>"), Exe));
        Assert.False(StartupRules.TaskStarts("not xml", Exe));
        Assert.False(StartupRules.TaskStarts(null, Exe));
    }
}
