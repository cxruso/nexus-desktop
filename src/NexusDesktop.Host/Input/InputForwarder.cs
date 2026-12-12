using System.Text.Json;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Host.Rendering;
using NexusDesktop.Windows.Desktop;
using NexusDesktop.Windows.Input;
using static NexusDesktop.Windows.Native.Win32;

namespace NexusDesktop.Host.Input;

/// <summary>
/// Forwards raw mouse input to the renderer of the monitor under the cursor, but only when the cursor is over bare
/// desktop. A press that starts on the desktop keeps the drag going (capture) until release, even over windows.
/// The renderer gets positions in physical pixels relative to its monitor.
/// </summary>
internal sealed class InputForwarder
{
    const int MoveIntervalMs = 8; // ~120 Hz is plenty for picking and camera drags

    readonly RendererHost _renderer;
    MonitorView _capture, _hover;
    PointerButtons _buttons;
    long _lastMove;

    public InputForwarder(RendererHost renderer) => _renderer = renderer;

    public void Reset() { _capture = null; _hover = null; _buttons = 0; }

    public void OnMouse(RawMouseEvent e)
    {
        if (_capture != null)
        {
            if (!_capture.Alive) { Reset(); return; }
            _buttons = (_buttons | e.Down) & ~e.Up;
            if (e.Up != 0) Send(_capture, "up", e);
            else if (e.IsMoveOnly) Throttled(_capture, e);
            if (_buttons == 0) _capture = null;
            return;
        }

        var v = _renderer.Views.FirstOrDefault(x => x.Bounds.Contains(e.X, e.Y));
        bool usable = v != null && v.Alive && v != _renderer.CommandView && v.State is ViewState.Active or ViewState.Static
                      && DesktopAttachment.IsDesktopAt(new POINT { X = e.X, Y = e.Y });
        if (!usable)
        {
            if (_hover != null) { _hover.Post("{\"type\":\"pointer\",\"e\":\"leave\"}"); _hover = null; }
            return;
        }
        if (_hover != v)
        {
            _hover?.Post("{\"type\":\"pointer\",\"e\":\"leave\"}");
            _hover = v;
        }
        if (e.Down != 0)
        {
            _buttons |= e.Down;
            _capture = v;
            Send(v, "down", e);
        }
        else if (e.Up != 0) { _buttons &= ~e.Up; Send(v, "up", e); }
        else if (e.Wheel != 0) Send(v, "wheel", e);
        else Throttled(v, e);
    }

    void Throttled(MonitorView v, RawMouseEvent e)
    {
        long now = Environment.TickCount64;
        if (now - _lastMove < MoveIntervalMs) return;
        _lastMove = now;
        Send(v, "move", e);
    }

    void Send(MonitorView v, string kind, RawMouseEvent e) =>
        v.Post(JsonSerializer.Serialize(new { type = "pointer", e = kind, x = e.X - v.Bounds.X, y = e.Y - v.Bounds.Y, b = (int)_buttons, d = e.Wheel }));
}
