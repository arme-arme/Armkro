using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Armchro.App.Infrastructure;

internal static class NativeMethods
{
    private const int SmCxSizeFrame = 32;
    private const int SmCxPaddedBorder = 92;
    private const int MonitorDefaultToNearest = 2;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    /// <summary>Puts a child window (a hosted web view) above its siblings without moving, sizing or activating it.</summary>
    public static void BringChildToTop(IntPtr hwnd)
    {
        const uint NoSize = 0x0001, NoMove = 0x0002, NoActivate = 0x0010, ShowWindow = 0x0040;
        SetWindowPos(hwnd, IntPtr.Zero /* HWND_TOP */, 0, 0, 0, 0, NoSize | NoMove | NoActivate | ShowWindow);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    /// <summary>Percentage of physical memory in use on the whole PC (0-100), or -1 if unknown.</summary>
    public static int SystemMemoryLoad()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? (int)status.MemoryLoad : -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public int Flags;
    }

    /// <summary>How far a maximized borderless window overhangs the screen (in device pixels).</summary>
    public static int MaximizedOverhang => GetSystemMetrics(SmCxSizeFrame) + GetSystemMetrics(SmCxPaddedBorder);

    /// <summary>Modifier keys from the physical keyboard (reliable even when focus is inside the web view).</summary>
    public static ModifierKeys CurrentModifiers()
    {
        var mods = ModifierKeys.None;
        if ((GetAsyncKeyState(VkControl) & 0x8000) != 0)
        {
            mods |= ModifierKeys.Control;
        }

        if ((GetAsyncKeyState(VkShift) & 0x8000) != 0)
        {
            mods |= ModifierKeys.Shift;
        }

        if ((GetAsyncKeyState(VkMenu) & 0x8000) != 0)
        {
            mods |= ModifierKeys.Alt;
        }

        return mods | Keyboard.Modifiers;
    }

    /// <summary>Bounds of the monitor showing the window, in WPF device-independent units.</summary>
    private static Rect? MonitorBounds(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return null;
        }

        return info.Monitor;
    }

    public static System.Windows.Rect? MonitorBoundsDip(Window window)
    {
        if (MonitorBounds(window) is not Rect r)
        {
            return null;
        }

        var source = PresentationSource.FromVisual(window);
        var m = source?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var topLeft = m.Transform(new Point(r.Left, r.Top));
        var bottomRight = m.Transform(new Point(r.Right, r.Bottom));
        return new System.Windows.Rect(topLeft, bottomRight);
    }

    /// <summary>Dark or light native title bar for standard (non-custom-chrome) windows.</summary>
    public static void SetDarkTitleBar(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            var value = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
        }
        catch
        {
            // Not supported on older Windows 10 builds.
        }
    }
}
