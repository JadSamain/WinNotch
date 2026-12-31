using System.Collections.Concurrent;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace WinNotch;

/// <param name="Battery">Null when the device does not tell.</param>
public record ConnectedDevice(string Name, string Glyph, int? Battery)
{
    public string Level => Battery is { } b ? $"{b} %" : "";
}

/// <summary>Connected Bluetooth devices. Events come from other threads.</summary>
public class BluetoothDevices
{
    const string Container = "System.Devices.Aep.ContainerId";
    const string BatteryLevel = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2"; // the one shown by Windows' settings
    const string Headphones = "\uE7F6", Speaker = "\uE7F5", Phone = "\uE8EA", Keyboard = "\uE765", Mouse = "\uE962", Gamepad = "\uE7FC", Other = "\uE702";

    readonly List<DeviceWatcher> _watchers = new(); // or they would be collected
    readonly ConcurrentDictionary<string, DeviceInformation> _connected = new();

    public event Action<ConnectedDevice>? Connected;

    public void Start()
    {
        Watch(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
        Watch(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
    }

    void Watch(string selector)
    {
        var listed = false; // the first ones were already connected
        var watcher = DeviceInformation.CreateWatcher(selector, new[] { Container }, DeviceInformationKind.AssociationEndpoint);
        watcher.EnumerationCompleted += (_, _) => listed = true;
        watcher.Updated += (_, _) => { }; // Windows reports nothing at all without it
        watcher.Removed += (_, device) => _connected.TryRemove(device.Id, out var _);
        watcher.Added += async (_, device) =>
        {
            // Some devices show up twice, as classic and as low energy.
            var known = _connected.Values.Any(d => Same(d, device));
            _connected[device.Id] = device;
            if (!listed || known) return;
            await Task.Delay(1500); // the battery level comes just after the connection
            if (_connected.ContainsKey(device.Id)) Connected?.Invoke(await DescribeAsync(device));
        };
        watcher.Start();
        _watchers.Add(watcher);
    }

    public async Task<IReadOnlyList<ConnectedDevice>> ListAsync() =>
        await Task.WhenAll(_connected.Values.GroupBy(d => ContainerOf(d) ?? (object)d.Id).Select(same => DescribeAsync(same.First())));

    static bool Same(DeviceInformation a, DeviceInformation b) => ContainerOf(a) is { } id && id == ContainerOf(b);
    static Guid? ContainerOf(DeviceInformation device) => device.Properties.TryGetValue(Container, out var id) ? id as Guid? : null;

    static async Task<ConnectedDevice> DescribeAsync(DeviceInformation device)
    {
        var glyph = Other;
        int? battery = null;
        try
        {
            if (device.Id.StartsWith("BluetoothLE", StringComparison.OrdinalIgnoreCase))
            {
                using var ble = await BluetoothLEDevice.FromIdAsync(device.Id);
                glyph = GlyphOfAppearance(ble?.Appearance.RawValue ?? 0);
            }
            else
            {
                using var classic = await BluetoothDevice.FromIdAsync(device.Id);
                glyph = GlyphOfClass(classic?.ClassOfDevice.RawValue ?? 0);
            }
            if (ContainerOf(device) is { } container)
                battery = (await DeviceInformation.FindAllAsync($"System.Devices.ContainerId:=\"{{{container}}}\"", new[] { BatteryLevel }, DeviceInformationKind.Device))
                    .Select(node => node.Properties[BatteryLevel]).OfType<byte>().Select(level => (int?)level).FirstOrDefault();
        }
        catch (Exception) { } // just disconnected: its name is enough
        return new(device.Name, glyph, battery);
    }

    /// <param name="value">Bluetooth class of device: major class in bits 8 to 12, minor class in bits 2 to 7.</param>
    public static string GlyphOfClass(uint value) => ((value >> 8) & 0x1F, (value >> 2) & 0x3F) switch
    {
        (4, 5) => Speaker,
        (4, _) => Headphones,
        (2, _) => Phone,
        (5, var minor) when (minor & 0x10) != 0 => Keyboard,
        (5, var minor) when (minor & 0x20) != 0 => Mouse,
        (5, 1 or 2) => Gamepad,
        _ => Other,
    };

    /// <param name="value">Bluetooth low energy appearance: category in the upper 10 bits.</param>
    public static string GlyphOfAppearance(ushort value) => (value >> 6, value & 0x3F) switch
    {
        (15, 1) => Keyboard,
        (15, 2) => Mouse,
        (15, 3 or 4) => Gamepad,
        (33, _) => Speaker,
        (37, _) => Headphones,
        (1, _) => Phone,
        _ => Other,
    };
}
