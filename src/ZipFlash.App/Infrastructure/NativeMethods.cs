using System.Runtime.InteropServices;

namespace ZipFlash.App.Infrastructure;

/// <summary>Win32 helpers so the custom chrome maximizes to the correct monitor work area.</summary>
internal static class NativeMethods
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int MonitorDefaultToNearest = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo monitorInfo);

    public static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            FixMaximizedBounds(hwnd, lParam);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static void FixMaximizedBounds(IntPtr hwnd, IntPtr lParam)
    {
        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref monitorInfo))
        {
            var work = monitorInfo.Work;
            var screen = monitorInfo.Monitor;
            var x = work.Left - screen.Left;
            var y = work.Top - screen.Top;
            var width = work.Right - work.Left;
            var height = work.Bottom - work.Top;

            info.MaxPosition.X = x;
            info.MaxPosition.Y = y;
            info.MaxSize.X = width;
            info.MaxSize.Y = height;
            info.MaxTrackSize.X = Math.Max(info.MaxTrackSize.X, width);
            info.MaxTrackSize.Y = Math.Max(info.MaxTrackSize.Y, height);
            Marshal.StructureToPtr(info, lParam, true);
        }
    }
}
