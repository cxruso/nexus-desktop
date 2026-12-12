#nullable enable
using System.Runtime.InteropServices;

namespace NexusDesktop.Windows.Audio;

/// <summary>
/// Core Audio's device enumerator, declared once for the whole process: two declarations of the same COM class
/// (Spotify's volume, D65, and the Windows volume, D74) made .NET refuse the second ("Unable to cast object of type
/// 'MMDeviceEnumeratorCom' to type 'MMDeviceEnumeratorCom'"). Declared only up to the methods used; COM calls go by
/// position in the interface.
/// </summary>
internal static class CoreAudio
{
    public static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        /// <summary>E_NOTFOUND when there is no such device.</summary>
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceCollection { void GetCount(out int count); void Item(int index, out IMMDevice device); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice { void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance); }
}
