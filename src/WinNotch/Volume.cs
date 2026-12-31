using System.Runtime.InteropServices;

namespace WinNotch;

/// <summary>Volume of the current output device. Looked up each time, as the user may switch to a headset.</summary>
static class Volume
{
    /// <returns>Null without any output device.</returns>
    public static (int Percent, bool Muted)? Read()
    {
        try
        {
            var volume = Current();
            volume.GetMasterVolumeLevelScalar(out var level);
            volume.GetMute(out var muted);
            return ((int)Math.Round(level * 100), muted);
        }
        catch (COMException) { return null; }
    }

    public static void Set(int percent) => Try(v => v.SetMasterVolumeLevelScalar(percent / 100f, IntPtr.Zero));
    public static void Mute(bool muted) => Try(v => v.SetMute(muted, IntPtr.Zero));

    static void Try(Action<IAudioEndpointVolume> action)
    {
        try { action(Current()); } catch (COMException) { } // the device was just unplugged
    }

    static IAudioEndpointVolume Current()
    {
        ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(0, 1, out var device); // output, multimedia
        device.Activate(typeof(IAudioEndpointVolume).GUID, 1, IntPtr.Zero, out var volume);
        return (IAudioEndpointVolume)volume;
    }

    // Only the few methods used here: _VtblGap{n}_{count} skips the others.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void _VtblGap1_1();
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(in Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void _VtblGap1_4();
        void SetMasterVolumeLevelScalar(float level, IntPtr context);
        void _VtblGap2_1();
        void GetMasterVolumeLevelScalar(out float level);
        void _VtblGap3_4();
        void SetMute(bool muted, IntPtr context);
        void GetMute(out bool muted);
    }
}
