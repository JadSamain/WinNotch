using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinNotch;

/// <summary>
/// Apple Music tells Windows it accepted a new position, then ignores it. Its own slider does work, so move that one
/// through Windows' accessibility API.
/// </summary>
static class AppleMusic
{
    const int AutomationId = 30011, RangeValuePattern = 10003, Descendants = 4;

    public static bool Is(string app) => app.StartsWith("AppleInc.AppleMusicWin", StringComparison.Ordinal);

    /// <summary>Takes a few hundred milliseconds: not for the UI thread. While paused, it applies when the song resumes.</summary>
    public static bool Seek(TimeSpan position)
    {
        // The managed API cannot turn this off, and would bring Apple Music in front of the user's work.
        var automation = (IUIAutomation2)new CUIAutomation8();
        automation.AutoSetFocus = false;
        foreach (var process in Process.GetProcessesByName("AppleMusic"))
            using (process)
            {
                if (process.MainWindowHandle == IntPtr.Zero) continue;
                var slider = automation.ElementFromHandle(process.MainWindowHandle)
                    ?.FindFirst(Descendants, automation.CreatePropertyCondition(AutomationId, "LCDScrubber")); // in seconds
                if (slider?.GetCurrentPattern(RangeValuePattern) is not IRangeValuePattern value) continue;
                value.SetValue(position.TotalSeconds);
                return true;
            }
        return false;
    }

    // Only the few methods used here: _VtblGap{n}_{count} skips the others.
    [ComImport, Guid("e22ad333-b25f-460c-83d0-0581107395c9")]
    class CUIAutomation8 { }

    [ComImport, Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation2
    {
        void _VtblGap1_3();
        IElement? ElementFromHandle(IntPtr window);
        void _VtblGap2_16();
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object CreatePropertyCondition(int property, [MarshalAs(UnmanagedType.Struct)] object value);
        void _VtblGap3_34();
        bool AutoSetFocus { get; set; }
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IElement
    {
        void _VtblGap1_2();
        IElement? FindFirst(int scope, [MarshalAs(UnmanagedType.IUnknown)] object condition);
        void _VtblGap2_10();
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object? GetCurrentPattern(int pattern);
    }

    [ComImport, Guid("59213f4f-7346-49e5-b120-80555987a148"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRangeValuePattern
    {
        void SetValue(double value);
    }
}
