using System.Runtime.InteropServices;

namespace Cache.App;

/// <summary>The Win32 the app's windows need: a hidden window, the tray, hotkeys, and placing a panel at the top of the screen.</summary>
internal static class Native
{
    // MARK: - Messages

    internal const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016, WM_NULL = 0x0000;
    internal const uint WM_HOTKEY = 0x0312, WM_CLIPBOARDUPDATE = 0x031D, WM_APP = 0x8000, WM_DISPLAYCHANGE = 0x007E, WM_DPICHANGED = 0x02E0;
    internal const uint WM_CONTEXTMENU = 0x007B, WM_MOUSEMOVE = 0x0200, WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_ERASEBKGND = 0x0014;

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int Left, Top, Right, Bottom; }

    internal delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WNDCLASSEX
    {
        public uint Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string? MenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string ClassName;
        public IntPtr SmallIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern ushort RegisterClassEx(ref WNDCLASSEX info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr CreateWindowEx(uint exStyle, string className, string? name, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr FindWindow(string className, string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    internal static extern int FillRect(IntPtr hdc, in RECT rect, IntPtr brush);

    [DllImport("gdi32.dll")]
    internal static extern IntPtr GetStockObject(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    internal const uint MB_ICONERROR = 0x10;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int MessageBox(IntPtr owner, string text, string title, uint kind);

    // MARK: - Hotkey

    internal const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    // MARK: - Tray

    internal const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    internal const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NOTIFYICONDATA
    {
        public uint Size;
        public IntPtr Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    internal static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForSystem();

    internal const uint MF_STRING = 0, MF_CHECKED = 8, MF_SEPARATOR = 0x800;
    internal const uint TPM_RIGHTBUTTON = 2, TPM_RETURNCMD = 0x100, TPM_NONOTIFY = 0x80, TPM_BOTTOMALIGN = 0x20;

    [DllImport("user32.dll")]
    internal static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);

    [DllImport("user32.dll")]
    internal static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyMenu(IntPtr menu);

    // MARK: - Windows on screen

    internal const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    internal const long WS_POPUP = 0x80000000L, WS_CAPTION = 0x00C00000L, WS_THICKFRAME = 0x00040000L, WS_SYSMENU = 0x00080000L;
    internal const uint WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    internal static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    internal static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    internal static readonly IntPtr HWND_TOPMOST = new(-1);
    internal const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20, SWP_SHOWWINDOW = 0x40, SWP_HIDEWINDOW = 0x80;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetTopWindow(IntPtr parent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint which);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out uint value, uint size);

    /// <summary>
    /// The app you were in, for when the taskbar or the Start menu is in front:
    /// the nearest ordinary window, which can be Cache's own Settings. Zero when there is only the desktop.
    /// </summary>
    internal static IntPtr AppBehind()
    {
        const uint Next = 2, Cloaked = 14;
        // The taskbar, the Start menu and Cache's own panel are among these.
        const long NotAnApp = WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        var hwnd = GetTopWindow(IntPtr.Zero);
        // Windows come and go while they are counted, so not forever.
        for (var seen = 0; hwnd != IntPtr.Zero && hwnd != GetShellWindow() && seen < 1_000; hwnd = GetWindow(hwnd, Next), seen++)
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || (GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & NotAnApp) != 0) continue;
            // On another virtual desktop, or a Store app that is asleep.
            if (DwmGetWindowAttribute(hwnd, Cloaked, out var cloaked, sizeof(uint)) == 0 && cloaked != 0) continue;
            return hwnd;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint mine, uint theirs, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsHungAppWindow(IntPtr hwnd);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    /// <summary>In front, with the keyboard. When Windows refuses at first, it is asked again as part of the app in front.</summary>
    internal static void BringToFront(IntPtr hwnd)
    {
        SetForegroundWindow(hwnd);
        var front = GetForegroundWindow();
        if (front == hwnd || front == IntPtr.Zero || IsHungAppWindow(front)) return;
        uint theirs = GetWindowThreadProcessId(front, out _), mine = GetCurrentThreadId();
        if (theirs == 0 || theirs == mine || !AttachThreadInput(mine, theirs, true)) return;
        SetForegroundWindow(hwnd);
        AttachThreadInput(mine, theirs, false);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    internal static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("shcore.dll")]
    internal static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MONITORINFO
    {
        public uint Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    internal static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint milliseconds, IntPtr callback);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool KillTimer(IntPtr hwnd, UIntPtr id);

    internal const uint WM_TIMER = 0x0113;

    /// <summary>Hands pages that aren't in use back to Windows.</summary>
    [DllImport("psapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EmptyWorkingSet(IntPtr process);

    // MARK: - Desktop

    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, in uint value, uint size);

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWM_BLURBEHIND
    {
        public uint Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Enable;
        public IntPtr Region;
        [MarshalAs(UnmanagedType.Bool)] public bool TransitionOnMaximized;
    }

    [DllImport("dwmapi.dll")]
    internal static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, in DWM_BLURBEHIND blur);

    [DllImport("gdi32.dll")]
    internal static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteObject(IntPtr handle);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    internal static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    internal delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("shell32.dll")]
    internal static extern int SHQueryUserNotificationState(out int state);

    /// <summary>A game, a film or a slideshow has the whole screen. Nothing of Cache's should appear over it.</summary>
    internal static bool SomethingIsFullScreen => SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;

    // MARK: - A small picture as a window

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION { public byte Operation, Flags, Opacity, Format; }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr thing);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref Cache.Core.Interop.Win32.BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr screen, in POINT at, in Cache.Core.Interop.Win32.SIZE size, IntPtr source, in POINT from, uint colorKey, in BLENDFUNCTION blend, uint flags);

    /// <summary>Gives a layered window its picture: rows from the top, four bytes a pixel, colours multiplied by the opacity.</summary>
    internal static void ShowPicture(IntPtr hwnd, POINT at, int width, int height, byte[] pixels)
    {
        var info = new Cache.Core.Interop.Win32.BITMAPINFOHEADER
        {
            Size = (uint)Marshal.SizeOf<Cache.Core.Interop.Win32.BITMAPINFOHEADER>(), Width = width, Height = -height, Planes = 1, BitCount = 32,
        };
        var source = CreateCompatibleDC(IntPtr.Zero);
        var bitmap = CreateDIBSection(source, ref info, 0, out var bits, IntPtr.Zero, 0);
        if (bitmap != IntPtr.Zero)
        {
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            var before = SelectObject(source, bitmap);
            const byte PerPixel = 1;
            const uint Alpha = 2;
            UpdateLayeredWindow(hwnd, IntPtr.Zero, at, new Cache.Core.Interop.Win32.SIZE { Width = width, Height = height }, source, default, 0,
                new BLENDFUNCTION { Opacity = 255, Format = PerPixel }, Alpha);
            SelectObject(source, before);
            DeleteObject(bitmap);
        }
        DeleteDC(source);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    /// <summary>Whether what fills a screen fills this one.</summary>
    internal static bool SomethingFills(IntPtr monitor) => SomethingIsFullScreen && MonitorFromWindow(GetForegroundWindow(), 0) == monitor;

    internal static void HideFromScreenshots(IntPtr hwnd)
    {
        const uint ExcludeFromCapture = 0x11;
        SetWindowDisplayAffinity(hwnd, ExcludeFromCapture);
    }

    // MARK: - Knowing when something fills the screen

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint Size;
        public IntPtr Window;
        public uint CallbackMessage, Edge;
        public RECT Bounds;
        public IntPtr Parameter;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

    /// <summary>What the taskbar's own neighbours are told: 1, it moved; 2, something fills the screen or no longer does.</summary>
    internal const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;

    /// <summary>Asks to be told what the taskbar is told. Takes no room on the screen.</summary>
    internal static void ListenToTaskbar(IntPtr hwnd, uint message)
    {
        var data = new APPBARDATA { Size = (uint)Marshal.SizeOf<APPBARDATA>(), Window = hwnd, CallbackMessage = message };
        SHAppBarMessage(0, ref data);
    }

    internal static void StopListeningToTaskbar(IntPtr hwnd)
    {
        var data = new APPBARDATA { Size = (uint)Marshal.SizeOf<APPBARDATA>(), Window = hwnd };
        SHAppBarMessage(1, ref data);
    }

    // MARK: - Transparency

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size, ThreadType, ApartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

    private static IntPtr _systemQueue;

    /// <summary>The system's compositor wants a system dispatcher queue on the thread, beside WinUI's own.</summary>
    internal static void EnsureSystemDispatcherQueue()
    {
        if (_systemQueue != IntPtr.Zero || Windows.System.DispatcherQueue.GetForCurrentThread() is not null) return;
        var options = new DispatcherQueueOptions { Size = Marshal.SizeOf<DispatcherQueueOptions>(), ThreadType = 2, ApartmentType = 2 };
        _ = CreateDispatcherQueueController(options, out _systemQueue);
    }
}
