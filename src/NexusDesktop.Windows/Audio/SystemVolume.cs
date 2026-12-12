#nullable enable
using System.Runtime.InteropServices;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Windows.Audio;

/// <summary>
/// D74: the Windows volume of the default playback device, the level the taskbar's volume slider shows and sets.
/// With Sonar installed that device is one of Sonar's virtual devices (here its Gaming channel), exactly as for the
/// taskbar. Core Audio only; never called on the UI thread (reads from AudioSource's refresh, writes from a worker).
/// </summary>
public static class SystemVolume
{
    /// <summary>The default playback device's volume, 0..1, and whether it is muted; null without a playback device.</summary>
    public static (float level, bool muted)? Get()
    {
        var v = Endpoint();
        if (v == null) return null;
        v.GetMasterVolumeLevelScalar(out float level);
        v.GetMute(out bool muted);
        return (level, muted);
    }

    // the ring sends many values while it is dragged: only the latest one is applied, by one worker at a time
    static int _pending = -1, _running;

    /// <summary>Sets the volume (0..100) in the background; values sent faster than it can apply are skipped.</summary>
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
                var v = Endpoint();
                if (v == null) { Log.Debug("audio: no default playback device to set the volume on"); continue; }
                var context = Guid.Empty;
                v.SetMasterVolumeLevelScalar(p / 100f, ref context);
            }
        }
        catch (Exception ex) { Log.Warn($"audio: cannot set the volume ({ex.Message})"); }
        finally
        {
            Volatile.Write(ref _running, 0);
            if (Volatile.Read(ref _pending) >= 0 && Interlocked.CompareExchange(ref _running, 1, 0) == 0) Task.Run(Worker);
        }
    }

    static IAudioEndpointVolume? Endpoint()
    {
        // eRender, eMultimedia: the device the taskbar's slider controls
        if (CoreAudio.Enumerator().GetDefaultAudioEndpoint(0, 1, out var device) != 0 || device == null) return null;
        var iid = typeof(IAudioEndpointVolume).GUID;
        device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object volume);
        return (IAudioEndpointVolume)volume;
    }

    // the endpoint's volume, declared only up to the methods used (the device enumerator is in CoreAudio)
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void _RegisterControlChangeNotify(); void _UnregisterControlChangeNotify(); void _GetChannelCount();
        void _SetMasterVolumeLevel();
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void _GetMasterVolumeLevel();
        void GetMasterVolumeLevelScalar(out float level);
        void _SetChannelVolumeLevel(); void _SetChannelVolumeLevelScalar(); void _GetChannelVolumeLevel(); void _GetChannelVolumeLevelScalar();
        void _SetMute();
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
