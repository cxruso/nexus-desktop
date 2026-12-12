#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Windows.Telemetry;

/// <summary>
/// Spotify's volume in the Windows Volume Mixer (the user's choice: Spotify only, not the master volume; D65): the
/// level of Spotify's audio sessions, through Core Audio. Spotify's own in-app slider cannot be reached from outside.
/// All active playback devices are searched, since Spotify may play to a device other than the default (here a
/// SteelSeries Sonar virtual device). Spotify has a session only once it has played something since it started.
/// Never called on the UI thread: reads come from MediaSource's background refresh, writes from a worker.
/// </summary>
public static class SpotifyAudio
{
    /// <summary>Spotify's volume, 0..1 (its first session's), or null when Spotify has no audio session.</summary>
    public static float? GetVolume()
    {
        foreach (var v in Sessions())
        {
            v.GetMasterVolume(out float level);
            return level;
        }
        return null;
    }

    // the slider sends many values while it is dragged: only the latest one is applied, by one worker at a time
    static int _pending = -1, _running;

    /// <summary>Sets Spotify's volume (0..100) in the background; values sent faster than it can apply are skipped.</summary>
    public static void Request(int percent)
    {
        Interlocked.Exchange(ref _pending, Math.Clamp(percent, 0, 100));
        if (Interlocked.CompareExchange(ref _running, 1, 0) == 0) Task.Run(Worker);
    }

    static void Worker()
    {
        try
        {
            int p;
            while ((p = Interlocked.Exchange(ref _pending, -1)) >= 0)
            {
                int n = 0;
                var context = Guid.Empty;
                foreach (var v in Sessions()) { v.SetMasterVolume(p / 100f, ref context); n++; }
                if (n == 0) Log.Debug("media: no Spotify audio session to set the volume on");
            }
        }
        catch (Exception ex) { Log.Warn($"media: cannot set Spotify's volume ({ex.Message})"); }
        finally
        {
            Volatile.Write(ref _running, 0);
            // a value that arrived while this worker was finishing
            if (Volatile.Read(ref _pending) >= 0 && Interlocked.CompareExchange(ref _running, 1, 0) == 0) Task.Run(Worker);
        }
    }

    /// <summary>The volume controls of Spotify's audio sessions on every active playback device.</summary>
    static List<ISimpleAudioVolume> Sessions()
    {
        var found = new List<ISimpleAudioVolume>();
        var enumerator = Audio.CoreAudio.Enumerator();
        enumerator.EnumAudioEndpoints(0 /* eRender */, 1 /* DEVICE_STATE_ACTIVE */, out var devices);
        devices.GetCount(out int count);
        for (int i = 0; i < count; i++)
        {
            devices.Item(i, out var device);
            var iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object manager);
            ((IAudioSessionManager2)manager).GetSessionEnumerator(out var sessions);
            sessions.GetCount(out int n);
            for (int j = 0; j < n; j++)
            {
                sessions.GetSession(j, out object session);
                if (((IAudioSessionControl2)session).GetProcessId(out uint pid) == 0 && IsSpotify(pid))
                    found.Add((ISimpleAudioVolume)session);
            }
        }
        return found;
    }

    static bool IsSpotify(uint pid)
    {
        if (pid == 0) return false;
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName.Equals("Spotify", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }   // the process has just ended
    }

    // the session interfaces, declared only up to the methods used (the device enumerator is in Audio.CoreAudio)
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        void _GetAudioSessionControl(); void _GetSimpleAudioVolume();
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator { void GetCount(out int count); void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session); }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl's nine methods, then two of IAudioSessionControl2's own
        void _GetState(); void _GetDisplayName(); void _SetDisplayName(); void _GetIconPath(); void _SetIconPath();
        void _GetGroupingParam(); void _SetGroupingParam(); void _RegisterNotification(); void _UnregisterNotification();
        void _GetSessionIdentifier(); void _GetSessionInstanceIdentifier();
        /// <summary>S_OK for a one-process session; AUDCLNT_S_NO_SINGLEPROCESS (a success code) for shared ones.</summary>
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume { void SetMasterVolume(float level, ref Guid context); void GetMasterVolume(out float level); }
}
