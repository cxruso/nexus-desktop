using NexusDesktop.Core.Config;

namespace NexusDesktop.Core.Tests;

public class SettingsHotkeyTests
{
    [Fact]
    public void Settings_hotkey_defaults_to_ctrl_alt_shift_s_and_must_be_unique()
    {
        var c = DefaultRoom.Create();
        Assert.Equal("Ctrl+Alt+Shift+S", c.Input.SettingsHotkey);
        Assert.DoesNotContain(ConfigValidator.Validate(c), e => e.Contains("settingsHotkey"));
        c.Input.SettingsHotkey = c.Input.CommandHotkey;
        Assert.Contains(ConfigValidator.Validate(c), e => e.Contains("settingsHotkey"));
        c.Input.SettingsHotkey = "S";
        Assert.Contains(ConfigValidator.Validate(c), e => e.Contains("settingsHotkey"));
    }
}