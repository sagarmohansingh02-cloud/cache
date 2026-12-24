using System.Runtime.InteropServices;

namespace Cache.App;

/// <summary>
/// The dot at the middle of the screen's top edge, where a Mac has its notch.
/// Reach it with the pointer and Cache opens. There is one on every screen.
///
/// It is a small window of its own that hears the pointer arrive, so nothing
/// watches where the pointer goes.
/// </summary>
internal sealed class Dot : IDisposable
{
    private const string ClassName = "CacheDot";

    /// <summary>Of the dot, in effective pixels. The part that answers to the pointer is larger, and starts at the very edge.</summary>
    private const double Diameter = 8, Middle = 8, ZoneWidth = 32, ZoneHeight = 16;

    /// <summary>Quick enough to feel immediate, long enough that a pointer on its way to a browser tab doesn't open it.</summary>
    private const uint ArrivalDelay = 100;

    private const uint TaskbarMessage = Native.WM_APP + 1;

    private static readonly UIntPtr Arrival = 1, Departure = 2;

    /// <summary>One for the life of the app. Windows keeps its address, so it must never be collected.</summary>
    private static readonly Native.WndProc SharedProcedure = Procedure;
    private static bool _isRegistered;
    private static Dot? _current;

    private readonly Action<bool> _open;
    private readonly List<IntPtr> _windows = [];
    private readonly List<Place> _places = FindPlaces();
    private bool _isWaiting, _mustLeaveFirst;

    private readonly record struct Place(IntPtr Monitor, int X, int Y, int Width, int Height, double Scale);

    private delegate bool MonitorProc(IntPtr monitor, IntPtr hdc, IntPtr bounds, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorProc callback, IntPtr data);

    /// <param name="open">Given true for a click or a tap, false when the pointer only arrived.</param>
    public Dot(Action<bool> open)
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

        foreach (var place in _places)
        {
            const uint Extra = Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE;
            var window = Native.CreateWindowEx(Extra, ClassName, null, unchecked((uint)Native.WS_POPUP), place.X, place.Y, place.Width, place.Height, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero) continue;
            Native.ShowPicture(window, new Native.POINT { X = place.X, Y = place.Y }, place.Width, place.Height, Draw(place.Width, place.Height, place.Scale));
            // Not in your screenshots and recordings.
            Native.HideFromScreenshots(window);
            Native.ListenToTaskbar(window, TaskbarMessage);
            Show(window, !Native.SomethingFills(place.Monitor));
            _windows.Add(window);
        }
        IgnorePointerAlreadyHere();
    }

    /// <summary>False once a screen was added, removed, resized or scaled, or the taskbar took the top of one.</summary>
    public bool IsInPlace => _places.SequenceEqual(FindPlaces());

    private static List<Place> FindPlaces()
    {
        var places = new List<Place>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var about = new Native.MONITORINFO { Size = (uint)Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(monitor, ref about)) return true;
            var scale = Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
            int width = (int)Math.Round(ZoneWidth * scale), height = (int)Math.Round(ZoneHeight * scale);
            places.Add(new(monitor, about.Monitor.Left + ((about.Monitor.Right - about.Monitor.Left - width) / 2), about.Work.Top, width, height, scale));
            return true;
        }, IntPtr.Zero);
        return places;
    }

    private static void Show(IntPtr window, bool isVisible) => Native.SetWindowPos(window, Native.HWND_TOPMOST, 0, 0, 0, 0,
        Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | (isVisible ? Native.SWP_SHOWWINDOW : Native.SWP_HIDEWINDOW));

    /// <summary>
    /// The panel has gone, or the dot is new. A pointer that is on it now didn't
    /// come for it: it has to go and come back, or Esc would only open the panel again.
    /// </summary>
    public void IgnorePointerAlreadyHere()
    {
        var window = _windows.Find(IsOver);
        if (window == IntPtr.Zero) return;
        _mustLeaveFirst = true;
        Native.SetTimer(window, Departure, 400, IntPtr.Zero);
    }

    /// <summary>
    /// Black, with a thin light rim so it shows on a dark window too. The rest
    /// is one step above clear: a fully clear part isn't told about the pointer.
    /// </summary>
    private static byte[] Draw(int width, int height, double scale)
    {
        var pixels = new byte[width * height * 4];
        double middleX = width / 2.0, middleY = Middle * scale, radius = Diameter / 2 * scale, rim = Math.Max(1, scale);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var away = Math.Sqrt(Math.Pow(x + 0.5 - middleX, 2) + Math.Pow(y + 0.5 - middleY, 2));
                double black = Math.Clamp(radius - away + 0.5, 0, 1), light = 0.55 * (Math.Clamp(radius + rim - away + 0.5, 0, 1) - black);
                var i = ((y * width) + x) * 4;
                // Blue, green, red, opacity; the colours already multiplied by the opacity.
                pixels[i] = (byte)Math.Round((13 * black) + (255 * light));
                pixels[i + 1] = pixels[i + 2] = (byte)Math.Round((11 * black) + (255 * light));
                pixels[i + 3] = (byte)Math.Max(1, Math.Round(255 * (black + light)));
            }
        }
        return pixels;
    }

    private static IntPtr Procedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        // An exception that escapes into Windows ends the process.
        try
        {
            if (_current is { } dot && dot.Hears(hwnd, message, wParam, lParam)) return IntPtr.Zero;
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.TraceError($"Cache: {e}");
            return IntPtr.Zero;
        }
        return Native.DefWindowProc(hwnd, message, wParam, lParam);
    }

    private bool Hears(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case Native.WM_MOUSEMOVE:
                if (_isWaiting || _mustLeaveFirst) return true;
                _isWaiting = true;
                Native.SetTimer(hwnd, Arrival, ArrivalDelay, IntPtr.Zero);
                return true;

            case Native.WM_LBUTTONUP:
                Native.KillTimer(hwnd, Arrival);
                _isWaiting = false;
                _open(true);
                return true;

            case Native.WM_TIMER when (nuint)(nint)wParam == Arrival:
                Native.KillTimer(hwnd, Arrival);
                _isWaiting = false;
                const int LeftButton = 1;
                // Still here, not dragging a window past, and nothing has the whole screen.
                if (IsOver(hwnd) && (Native.GetAsyncKeyState(LeftButton) & 0x8000) == 0 && !Native.SomethingIsFullScreen) _open(false);
                return true;

            case Native.WM_TIMER when (nuint)(nint)wParam == Departure:
                if (IsOver(hwnd)) return true;
                Native.KillTimer(hwnd, Departure);
                _mustLeaveFirst = false;
                return true;

            // A film or a game that fills this screen shouldn't have a dot in it.
            case TaskbarMessage:
                if (wParam == Native.ABN_FULLSCREENAPP) Show(hwnd, lParam == IntPtr.Zero);
                return true;

            default: return false;
        }
    }

    private static bool IsOver(IntPtr hwnd) =>
        Native.GetCursorPos(out var at) && Native.GetWindowRect(hwnd, out var zone)
        && at.X >= zone.Left && at.X < zone.Right && at.Y >= zone.Top && at.Y < zone.Bottom;

    public void Dispose()
    {
        if (_current == this) _current = null;
        foreach (var window in _windows)
        {
            Native.StopListeningToTaskbar(window);
            Native.DestroyWindow(window);
        }
        _windows.Clear();
    }
}
