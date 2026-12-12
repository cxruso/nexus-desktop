using System.Runtime.InteropServices;
using NexusDesktop.Core.Logging;
using static NexusDesktop.Windows.Native.Win32;

namespace NexusDesktop.Windows.Input;

[Flags] public enum PointerButtons { None = 0, Left = 1, Right = 2, Middle = 4 }

/// <summary>One raw mouse event: which buttons went down/up, wheel delta, and the cursor position at that moment.</summary>
public readonly record struct RawMouseEvent(PointerButtons Down, PointerButtons Up, int Wheel, int X, int Y)
{
    public bool IsMoveOnly => Down == 0 && Up == 0 && Wheel == 0;
}

/// <summary>
/// Receives mouse input for the whole session (RIDEV_INPUTSINK) on a hidden host window, without hooks and without
/// stealing input from anyone. Only registered while some monitor shows the room.
/// </summary>
public sealed class RawMouseInput : IDisposable
{
    readonly IntPtr _target;
    readonly IntPtr _buf = Marshal.AllocHGlobal(256);
    public bool Registered { get; private set; }

    public RawMouseInput(IntPtr targetWindow) => _target = targetWindow;

    public void SetEnabled(bool on)
    {
        if (on == Registered) return;
        var d = new RAWINPUTDEVICE { UsagePage = 1, Usage = 2, Flags = on ? RIDEV_INPUTSINK : RIDEV_REMOVE, Target = on ? _target : IntPtr.Zero };
        bool ok = RegisterRawInputDevices(new[] { d }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        Registered = on && ok;
        Log.Debug($"raw mouse input {(on ? "registered" : "removed")} ok={ok}");
    }

    /// <summary>Decodes a WM_INPUT lParam. Returns false for non-mouse input.</summary>
    public bool TryRead(IntPtr hRawInput, out RawMouseEvent e)
    {
        e = default;
        uint header = (uint)(IntPtr.Size == 8 ? 24 : 16), size = 256;
        if (GetRawInputData(hRawInput, RID_INPUT, _buf, ref size, header) == unchecked((uint)-1)) return false;
        if (Marshal.ReadInt32(_buf, 0) != 0) return false; // RIM_TYPEMOUSE
        int off = (int)header;
        ushort flags = (ushort)Marshal.ReadInt16(_buf, off + 4);
        short data = Marshal.ReadInt16(_buf, off + 6);
        PointerButtons down = 0, up = 0;
        if ((flags & RI_MOUSE_LEFT_DOWN) != 0) down |= PointerButtons.Left;
        if ((flags & RI_MOUSE_RIGHT_DOWN) != 0) down |= PointerButtons.Right;
        if ((flags & RI_MOUSE_MIDDLE_DOWN) != 0) down |= PointerButtons.Middle;
        if ((flags & RI_MOUSE_LEFT_UP) != 0) up |= PointerButtons.Left;
        if ((flags & RI_MOUSE_RIGHT_UP) != 0) up |= PointerButtons.Right;
        if ((flags & RI_MOUSE_MIDDLE_UP) != 0) up |= PointerButtons.Middle;
        GetCursorPos(out var pt);
        e = new RawMouseEvent(down, up, (flags & RI_MOUSE_WHEEL) != 0 ? data : 0, pt.X, pt.Y);
        return true;
    }

    public void Dispose()
    {
        SetEnabled(false);
        Marshal.FreeHGlobal(_buf);
    }
}
