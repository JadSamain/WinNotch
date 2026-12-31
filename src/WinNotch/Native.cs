using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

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

    [DllImport("user32.dll")]
    public static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);

    /// <summary>Process name of the app in front, empty when it cannot be known.</summary>
    public static string FrontApp()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        try { using var process = Process.GetProcessById(id); return process.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return ""; } // just closed
    }

    public static void MakeNonActivating(IntPtr hwnd) =>
        SetWindowLongPtr(hwnd, GWL_EXSTYLE,
            (IntPtr)((long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));

    public static int QueryUserState() => SHQueryUserNotificationState(out var state) == 0 ? state : 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, int size, uint flags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern string SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token);

    public static string DownloadsFolder() =>
        SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero);

    /// <summary>Name and icon as Explorer shows them; the icon is null when the path does not exist.</summary>
    public static (string Name, BitmapSource? Icon) ShellInfo(string path)
    {
        const uint icon = 0x100, displayName = 0x200;
        var info = new SHFILEINFO();
        if (SHGetFileInfo(path, 0, ref info, Marshal.SizeOf(info), icon | displayName) == IntPtr.Zero || info.Icon == IntPtr.Zero)
            return (Path.GetFileName(path) is { Length: > 0 } name ? name : path, null);
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return (info.DisplayName, image);
        }
        finally { DestroyIcon(info.Icon); }
    }
}
