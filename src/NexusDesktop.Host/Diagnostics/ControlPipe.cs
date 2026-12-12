using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Host.Diagnostics;

/// <summary>
/// Development/test control channel (only started with --dev). One line in, one line out.
/// The pipe is restricted to the current user. Commands run on the UI thread via the supplied handler.
/// </summary>
internal sealed class ControlPipe
{
    public const string Name = "NexusDesktopCtl";
    readonly Func<string, Task<string>> _handler;
    readonly Control _ui;
    volatile bool _stopped;

    public ControlPipe(Control ui, Func<string, Task<string>> handler) { _ui = ui; _handler = handler; }

    public void Start()
    {
        var t = new Thread(Loop) { IsBackground = true, Name = "control-pipe" };
        t.Start();
        Log.Info($"dev control pipe \\\\.\\pipe\\{Name} listening (current user only)");
    }

    public void Stop() => _stopped = true;

    void Loop()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        while (!_stopped)
        {
            try
            {
                using var server = NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
                server.WaitForConnection();
                using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                var cmd = (reader.ReadLine() ?? "").Trim();
                if (cmd.Length > 4096) { writer.WriteLine("error: command too long"); continue; }
                var tcs = new TaskCompletionSource<string>();
                _ui.BeginInvoke(new Action(async () =>
                {
                    try { tcs.SetResult(await _handler(cmd)); }
                    catch (Exception ex) { tcs.SetResult("error: " + ex.Message); }
                }));
                writer.WriteLine(tcs.Task.Wait(30000) ? tcs.Task.Result.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n") : "error: timeout");
            }
            catch (Exception ex) { if (!_stopped) { Log.Debug("control pipe: " + ex.Message); Thread.Sleep(200); } }
        }
    }
}
