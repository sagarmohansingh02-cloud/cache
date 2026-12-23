using System.Runtime.InteropServices;

namespace Cache.App;

/// <summary>
/// The strip at the middle of the screen's top edge that opens Cache when the
/// pointer rests on it. Off unless switched on. Two pixels tall and all but
/// invisible, it hears the pointer arrive instead of watching where it goes.
/// </summary>
internal sealed class HotZone : IDisposable
{
    private const string ClassName = "CacheHotZone";
    private const double Width = 240;

    /// <summary>Long enough that crossing the edge on the way to a tab doesn't open it.</summary>
    private const uint Rest = 160;

    private static readonly UIntPtr RestTimer = 1;

    /// <summary>One for the life of the app. Windows keeps its address, so it must never be collected.</summary>
    private static readonly Native.WndProc SharedProcedure = Procedure;
    private static bool _isRegistered;
    private static HotZone? _current;

    private readonly Action _open;
    private readonly List<IntPtr> _windows = [];

    private delegate bool MonitorProc(IntPtr monitor, IntPtr hdc, IntPtr bounds, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorProc callback, IntPtr data);

    public HotZone(Action open)
    {
        _open = open;
        _current = this;
        var instance = Native.GetModuleHandle(null);
        if (!_isRegistered)
        {
            var info = new Native.WNDCLASSEX
            {
                Size = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(SharedProcedure),
                Instance = instance,
                ClassName = ClassName,
            };
            _isRegistered = Native.RegisterClassEx(ref info) != 0;
        }

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var about = new Native.MONITORINFO { Size = (uint)Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(monitor, ref about)) return true;
            var scale = Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
            var width = (int)(Width * scale);
            var x = about.Monitor.Left + ((about.Monitor.Right - about.Monitor.Left - width) / 2);
            const uint Extra = Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE;
            var window = Native.CreateWindowEx(Extra, ClassName, null, unchecked((uint)Native.WS_POPUP), x, about.Work.Top, width, 2, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero) return true;
            const uint Alpha = 2;
            // One step above nothing: a fully clear window isn't told about the pointer.
            Native.SetLayeredWindowAttributes(window, 0, 1, Alpha);
            Native.SetWindowPos(window, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            _windows.Add(window);
            return true;
        }, IntPtr.Zero);
    }

    private static IntPtr Procedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == Native.WM_MOUSEMOVE)
        {
            Native.SetTimer(hwnd, RestTimer, Rest, IntPtr.Zero);
            return IntPtr.Zero;
        }
        if (message == Native.WM_TIMER)
        {
            Native.KillTimer(hwnd, RestTimer);
            const int LeftButton = 1;
            // Still here, not dragging a window past, and nothing has the whole screen.
            if (IsOver(hwnd) && (Native.GetAsyncKeyState(LeftButton) & 0x8000) == 0 && !Native.SomethingIsFullScreen) _current?._open();
            return IntPtr.Zero;
        }
        return Native.DefWindowProc(hwnd, message, wParam, lParam);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Native.RECT rect);

    private static bool IsOver(IntPtr hwnd) =>
        Native.GetCursorPos(out var at) && GetWindowRect(hwnd, out var zone)
        && at.X >= zone.Left && at.X < zone.Right && at.Y >= zone.Top && at.Y < zone.Bottom;

    public void Dispose()
    {
        foreach (var window in _windows) Native.DestroyWindow(window);
        _windows.Clear();
        if (_current == this) _current = null;
    }
}
