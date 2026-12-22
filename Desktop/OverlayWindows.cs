using System.Runtime.InteropServices;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal static class OverlayWindows
{
    internal sealed record Monitor(IntPtr Handle, string Name, WorkArea WorkArea, bool Primary);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds;
        public Rect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    internal static void PreventActivation(IntPtr window)
    {
        const int extendedStyle = -20;
        const int noActivate = 0x08000000;
        const int toolWindow = 0x00000080;
        const int appWindow = 0x00040000;
        int style = GetWindowLong(window, extendedStyle);
        _ = SetWindowLong(window, extendedStyle, (style | noActivate | toolWindow) & ~appWindow);
    }

    internal static void Move(IntPtr window, DesktopPoint point)
    {
        const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010;
        _ = SetWindowPos(window, IntPtr.Zero, point.X, point.Y, 0, 0, noSize | noZOrder | noActivate);
    }

    internal static bool TryCursor(out DesktopPoint point)
    {
        bool available = GetCursorPos(out var cursor);
        point = new(cursor.X, cursor.Y);
        return available;
    }

    internal static bool TryRectangle(IntPtr window, out Rect rect) => GetWindowRect(window, out rect);

    internal static bool LeftButtonDown() => (GetAsyncKeyState(GetSystemMetrics(23) == 0 ? 1 : 2) & 0x8000) != 0;

    internal static IntPtr NearestMonitor(IntPtr window) => MonitorFromWindow(window, 2);

    internal static double Scale(IntPtr window)
    {
        uint dpi = GetDpiForWindow(window);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    internal static List<Monitor> Monitors()
    {
        var monitors = new List<Monitor>();
        _ = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
            if (GetMonitorInfo(handle, ref info))
                monitors.Add(new(handle, info.Device,
                    new(info.Work.Left, info.Work.Top, info.Work.Width, info.Work.Height), (info.Flags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return monitors;
    }

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr hdc, IntPtr bounds, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr handle, ref MonitorInfo info);
}
