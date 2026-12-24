using System.Runtime.InteropServices;
using Cache.Core;
using Cache.Core.Interop;

namespace Cache.App;

/// <summary>
/// The window nobody sees. Windows delivers news to windows — the clipboard
/// changed, the shortcut was pressed, the tray icon was clicked — so Cache keeps
/// one hidden and listens. Between messages it costs nothing: no polling, no
/// timers.
/// </summary>
internal sealed class HostWindow : IDisposable
{
    private const string ClassPrefix = "CacheHost.";
    private const uint TrayMessage = Native.WM_APP + 1, TaskbarMessage = Native.WM_APP + 2;
    private const int HotkeyId = 1;

    public static readonly uint OpenMessage = Native.RegisterWindowMessage("Cache.Open");
    public static readonly uint QuitMessage = Native.RegisterWindowMessage("Cache.Quit");
    private static readonly uint TaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

    /// <summary>Held in a field. Passed only to Windows, it would be collected, and the next message would crash the app.</summary>
    private readonly Native.WndProc _procedure;
    private readonly IntPtr _hwnd;
    private IntPtr _icon;
    private bool _hasTrayIcon;
    private string _tip = "Cache";

    public event Action? ClipboardChanged;
    public event Action? ShortcutPressed;
    public event Action? OpenRequested;
    public event Action? QuitRequested;
    public event Action? DisplaysChanged;
    public event Action? TaskbarRestarted;

    /// <summary>Asked for each time the tray icon is right-clicked. A null item is a separator.</summary>
    public Func<IReadOnlyList<TrayItem?>> TrayMenu { get; set; } = () => [];

    public sealed record TrayItem(string Title, Action Run, bool IsChecked = false);

    public HostWindow(string name)
    {
        _procedure = Procedure;
        var instance = Native.GetModuleHandle(null);
        var info = new Native.WNDCLASSEX
        {
            Size = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_procedure),
            Instance = instance,
            ClassName = ClassPrefix + name,
        };
        _ = Native.RegisterClassEx(ref info);
        // An ordinary window that is never shown, not a message-only one:
        // those never hear that Explorer restarted, and the tray icon would be lost.
        _hwnd = Native.CreateWindowEx(Native.WS_EX_TOOLWINDOW, info.ClassName, "Cache", unchecked((uint)Native.WS_POPUP), 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException($"Cache could not create its window ({Marshal.GetLastWin32Error()}).");
        Win32.AddClipboardFormatListener(_hwnd);
        Native.ListenToTaskbar(_hwnd, TaskbarMessage);
    }

    /// <summary>From a second copy of the app to the one already running. False when that one has no window yet.</summary>
    public static bool Tell(string name, uint message)
    {
        var window = Native.FindWindow(ClassPrefix + name, null);
        if (window == IntPtr.Zero) return false;
        // The copy just started by the user may come to the front; this passes that on.
        _ = Native.GetWindowThreadProcessId(window, out var process);
        Native.AllowSetForegroundWindow(process);
        return Native.PostMessage(window, message, IntPtr.Zero, IntPtr.Zero);
    }

    // MARK: - Shortcut

    /// <summary>False when another app already has it.</summary>
    public bool SetShortcut(string shortcut)
    {
        Native.UnregisterHotKey(_hwnd, HotkeyId);
        return Shortcuts.Parse(shortcut) is { } parsed && Native.RegisterHotKey(_hwnd, HotkeyId, parsed.Modifiers | Native.MOD_NOREPEAT, parsed.Key);
    }

    // MARK: - Tray

    public void ShowTrayIcon(string tip)
    {
        _tip = tip;
        if (_icon == IntPtr.Zero)
        {
            const int SmallIconWidth = 49;
            const uint Icon = 1, LoadFromFile = 0x10;
            var size = Native.GetSystemMetricsForDpi(SmallIconWidth, Native.GetDpiForSystem());
            _icon = Native.LoadImage(IntPtr.Zero, Path.Combine(AppContext.BaseDirectory, "Assets", "Cache.ico"), Icon, size, size, LoadFromFile);
        }
        var data = TrayData();
        // Change it if it is there, else add it. Windows can add an icon and still report that it didn't.
        _hasTrayIcon = Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref data) || Native.Shell_NotifyIcon(Native.NIM_ADD, ref data);
        if (!_hasTrayIcon) return;
        data.Version = 4;
        Native.Shell_NotifyIcon(Native.NIM_SETVERSION, ref data);
    }

    private Native.NOTIFYICONDATA TrayData() => new()
    {
        Size = (uint)Marshal.SizeOf<Native.NOTIFYICONDATA>(),
        Window = _hwnd,
        Id = 1,
        Flags = Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP | Native.NIF_SHOWTIP,
        CallbackMessage = TrayMessage,
        Icon = _icon,
        Tip = _tip,
        Info = string.Empty,
        InfoTitle = string.Empty,
    };

    private void ShowTrayMenu()
    {
        var items = TrayMenu();
        var menu = Native.CreatePopupMenu();
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is { } item) Native.AppendMenu(menu, Native.MF_STRING | (item.IsChecked ? Native.MF_CHECKED : 0), (UIntPtr)(i + 1), item.Title);
            else Native.AppendMenu(menu, Native.MF_SEPARATOR, UIntPtr.Zero, null);
        }
        Native.GetCursorPos(out var at);
        // Without both of these the menu won't close when you click elsewhere — a rule as old as the tray.
        Native.SetForegroundWindow(_hwnd);
        var chosen = Native.TrackPopupMenuEx(menu, Native.TPM_RIGHTBUTTON | Native.TPM_RETURNCMD | Native.TPM_NONOTIFY | Native.TPM_BOTTOMALIGN, at.X, at.Y, _hwnd, IntPtr.Zero);
        Native.PostMessage(_hwnd, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        Native.DestroyMenu(menu);
        if (chosen > 0) items[chosen - 1]?.Run();
    }

    // MARK: - Messages

    private IntPtr Procedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        // An exception that escapes into Windows ends the process.
        try
        {
            if (message == OpenMessage) { OpenRequested?.Invoke(); return IntPtr.Zero; }
            if (message == QuitMessage) { QuitRequested?.Invoke(); return IntPtr.Zero; }
            if (message == TaskbarCreated)
            {
                ShowTrayIcon(_tip);
                // The old taskbar took its list of listeners with it.
                Native.ListenToTaskbar(_hwnd, TaskbarMessage);
                TaskbarRestarted?.Invoke();
                return IntPtr.Zero;
            }
            switch (message)
            {
                case Native.WM_CLIPBOARDUPDATE:
                    ClipboardChanged?.Invoke();
                    return IntPtr.Zero;
                case Native.WM_HOTKEY:
                    ShortcutPressed?.Invoke();
                    return IntPtr.Zero;
                case Native.WM_DISPLAYCHANGE or Native.WM_DPICHANGED:
                    DisplaysChanged?.Invoke();
                    return IntPtr.Zero;
                case TaskbarMessage:
                    if (wParam == Native.ABN_POSCHANGED) DisplaysChanged?.Invoke();
                    return IntPtr.Zero;
                case TrayMessage:
                    var what = (uint)(lParam.ToInt64() & 0xFFFF);
                    const uint Selected = 0x400, KeySelected = 0x401;
                    if (what is Selected or KeySelected) OpenRequested?.Invoke();
                    else if (what == Native.WM_CONTEXTMENU) ShowTrayMenu();
                    return IntPtr.Zero;
                // Signing out, or an installer that needs the files.
                case Native.WM_CLOSE:
                    QuitRequested?.Invoke();
                    return IntPtr.Zero;
                case Native.WM_QUERYENDSESSION:
                    return new IntPtr(1);
                case Native.WM_ENDSESSION:
                    if (wParam != IntPtr.Zero) QuitRequested?.Invoke();
                    return IntPtr.Zero;
            }
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.TraceError($"Cache: {e}");
            return IntPtr.Zero;
        }
        return Native.DefWindowProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hasTrayIcon)
        {
            var data = TrayData();
            Native.Shell_NotifyIcon(Native.NIM_DELETE, ref data);
        }
        Native.UnregisterHotKey(_hwnd, HotkeyId);
        Win32.RemoveClipboardFormatListener(_hwnd);
        Native.StopListeningToTaskbar(_hwnd);
        Native.DestroyWindow(_hwnd);
        if (_icon != IntPtr.Zero) Native.DestroyIcon(_icon);
    }
}
