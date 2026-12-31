using System.Runtime.InteropServices;

namespace WinNotch;

/// <summary>Brightness of the main screen, in percent. Slow (tens of milliseconds): not for the UI thread.</summary>
public static class Brightness
{
    /// <returns>Null when the screen cannot be controlled.</returns>
    public static int? Read()
    {
        int? percent = null;
        if (OnMonitor((handle, min, value, max) => percent = ToPercent(min, value, max))) return percent;
        OnLaptopPanel("WmiMonitorBrightness", panel => percent = (int)panel.CurrentBrightness);
        return percent;
    }

    public static void Set(int percent)
    {
        if (!OnMonitor((handle, min, _, max) => SetMonitorBrightness(handle, FromPercent(min, percent, max))))
            OnLaptopPanel("WmiMonitorBrightnessMethods", panel => panel.WmiSetBrightness(1, percent)); // 1 s timeout
    }

    public static int ToPercent(uint min, uint value, uint max) =>
        max <= min ? 0 : (int)Math.Round((value - (double)min) / (max - min) * 100);

    public static uint FromPercent(uint min, int percent, uint max) => min + (uint)Math.Round((max - min) * percent / 100.0);

    /// <summary>External monitors answer over the video cable (DDC/CI).</summary>
    static bool OnMonitor(Action<IntPtr, uint, uint, uint> action)
    {
        var screen = MonitorFromPoint(default, 1); // the primary one
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(screen, out var count) || count == 0) return false;
        var monitors = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(screen, count, monitors)) return false;
        try
        {
            if (!GetMonitorBrightness(monitors[0].Handle, out var min, out var value, out var max)) return false;
            action(monitors[0].Handle, min, value, max);
            return true;
        }
        finally { DestroyPhysicalMonitors(count, monitors); }
    }

    /// <summary>Laptop panels only answer to WMI, reached through its scripting objects to avoid a dependency.</summary>
    static void OnLaptopPanel(string wmiClass, Action<dynamic> action)
    {
        try
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
            foreach (var panel in locator.ConnectServer(".", @"root\wmi").ExecQuery($"SELECT * FROM {wmiClass} WHERE Active = TRUE"))
                action(panel);
        }
        catch (Exception) { } // "not supported" on every desktop PC
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
    }

    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(long point, int flags);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr screen, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)]
    static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr screen, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)]
    static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint value, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr monitor, uint value);
}
