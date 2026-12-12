namespace NexusDesktop.Core.Input;

/// <summary>A parsed global hotkey such as "Ctrl+Alt+Shift+Space". Modifier flags use the Win32 MOD_* values.</summary>
public readonly record struct Hotkey(uint Modifiers, uint VirtualKey, string Text)
{
    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8;

    static readonly Dictionary<string, uint> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Esc"] = 0x1B, ["Escape"] = 0x1B, ["Home"] = 0x24, ["End"] = 0x23,
        ["Insert"] = 0x2D, ["Delete"] = 0x2E, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Pause"] = 0x13,
        ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27,
    };

    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        uint mods = 0, vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= ModControl; continue;
                case "alt": mods |= ModAlt; continue;
                case "shift": mods |= ModShift; continue;
                case "win": mods |= ModWin; continue;
            }
            if (vk != 0) return false; // two non-modifier keys
            if (raw.Length == 1 && char.IsLetterOrDigit(raw[0])) vk = char.ToUpperInvariant(raw[0]);
            else if (raw.Length is 2 or 3 && (raw[0] is 'F' or 'f') && int.TryParse(raw[1..], out int f) && f is >= 1 and <= 24) vk = (uint)(0x70 + f - 1);
            else if (Named.TryGetValue(raw, out var n)) vk = n;
            else return false;
        }
        // A global hotkey without a modifier would swallow the key system-wide.
        if (vk == 0 || mods == 0) return false;
        hotkey = new Hotkey(mods, vk, text.Trim());
        return true;
    }

    public override string ToString() => Text;
}
