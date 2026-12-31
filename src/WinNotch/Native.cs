using System.Runtime.InteropServices;

namespace WinNotch;

static class Native
{
    const int GWL_EXSTYLE = -20;
    const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("shell32.dll")]
    static extern int SHQueryUserNotificationState(out int state);

    public static void MakeNonActivating(IntPtr hwnd) =>
        SetWindowLongPtr(hwnd, GWL_EXSTYLE,
            (IntPtr)((long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));

    public static int QueryUserState() => SHQueryUserNotificationState(out var state) == 0 ? state : 0;
}
