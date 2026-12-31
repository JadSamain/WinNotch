using System.Runtime.InteropServices;
using Windows.Devices.Radios;

namespace WinNotch;

/// <summary>Wi-Fi, Bluetooth and airplane mode. Null means this PC does not have it.</summary>
class Radios
{
    IReadOnlyList<Radio> _all = Array.Empty<Radio>();

    public bool? Wifi => IsOn(RadioKind.WiFi);
    public bool? Bluetooth => IsOn(RadioKind.Bluetooth);
    public bool? Airplane { get; private set; }

    bool? IsOn(RadioKind kind) => _all.FirstOrDefault(r => r.Kind == kind) is { } radio ? radio.State == RadioState.On : null;

    public async Task ReadAsync()
    {
        try
        {
            _all = await Radio.GetRadiosAsync();
            Airplane = null;
            if (_all.Count == 0) return;
            Manager().GetSystemRadioState(out _, out var on, out _);
            Airplane = on == 0;
        }
        catch (Exception) { } // airplane mode has no official API: without it, the other buttons still work
    }

    public async Task ToggleAsync(RadioKind kind)
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return;
            var state = IsOn(kind) == true ? RadioState.Off : RadioState.On;
            foreach (var radio in _all.Where(r => r.Kind == kind)) await radio.SetStateAsync(state);
        }
        catch (Exception) { } // the adapter was just unplugged: the next reading will tell
    }

    public Task ToggleAirplaneAsync()
    {
        var radiosOn = Airplane == true ? 1 : 0;
        return Task.Run(() => { try { Manager().SetSystemRadioState(radiosOn); } catch (Exception) { } });
    }

    static IRadioManager Manager() => (IRadioManager)new RadioManager();

    // Undocumented, it is what the Windows quick settings use.
    [ComImport, Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6")]
    class RadioManager { }

    [ComImport, Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRadioManager
    {
        void _VtblGap1_2();
        void GetSystemRadioState(out int enabled, out int on, out int reason);
        void SetSystemRadioState(int on);
    }
}
