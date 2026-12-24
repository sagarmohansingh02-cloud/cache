using System.Numerics;
using Cache.Core;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace Cache.App;

/// <summary>
/// The panel at the top of the screen: its window, how it opens and closes, and
/// the small confirmation that shares it. What is on it lives in the other
/// halves of this class.
///
/// Built once and kept, so opening is a matter of showing it.
/// </summary>
public sealed partial class PanelWindow : Window
{
    private const double MaxWidth = 840, PanelHeight = 216, Shoulder = 10, BottomRadius = 22;
    private const double PeekWidth = 156, PeekHeight = 32;

    private enum Phase { Closed, Peek, Open }

    /// <summary>Cards are made by the list, which can't hand them anything. There is one panel, and this is it.</summary>
    internal static PanelWindow? Shared { get; private set; }

    private readonly Services _services;
    private readonly IntPtr _hwnd;
    private readonly Compositor _compositor;
    private readonly RectangleClip _clip;
    private readonly DispatcherQueueTimer _pointerTimer, _peekTimer, _undoTimer, _restTimer;
    private readonly Windows.UI.ViewManagement.UISettings _system = new();

    private Phase _phase = Phase.Closed;
    private Native.RECT _screen;
    private double _scale = 1, _width = MaxWidth;
    private IntPtr _previousWindow;
    private bool _isActive, _pointerHasBeenInside, _isDragging;
    private int _openMenus;
    private DateTimeOffset _outsideSince;

    /// <summary>Fixed when the panel opens, so every card's "5 min ago" agrees.</summary>
    internal DateTimeOffset OpenedAt { get; private set; } = DateTimeOffset.Now;

    public bool IsOpen => _phase == Phase.Open;

    /// <summary>The panel is off the screen again, and what was under it is uncovered.</summary>
    public event Action? HasClosed;

    internal PanelWindow(Services services)
    {
        _services = services;
        Shared = this;
        InitializeComponent();

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += (_, e) => { e.Cancel = true; Close(giveBackFocus: true); };
        SystemBackdrop = new TransparentBackdrop();
        TransparentBackdrop.Strip(_hwnd);

        _compositor = ElementCompositionPreview.GetElementVisual(Body).Compositor;
        _clip = _compositor.CreateRectangleClip();
        _clip.BottomLeftRadius = _clip.BottomRightRadius = new Vector2((float)BottomRadius);
        ElementCompositionPreview.GetElementVisual(Body).Clip = _clip;
        foreach (UIElement part in new UIElement[] { LeftShoulder, RightShoulder, Peek }) ElementCompositionPreview.SetIsTranslationEnabled(part, true);

        _pointerTimer = Timer(TimeSpan.FromMilliseconds(70), repeats: true, CheckPointer);
        _peekTimer = Timer(TimeSpan.FromMilliseconds(1_600), repeats: false, EndPeek);
        _undoTimer = Timer(TimeSpan.FromSeconds(5), repeats: false, FinishRemovals);
        _restTimer = Timer(TimeSpan.FromSeconds(20), repeats: false, Rest);

        Activated += OnActivated;
        SetUpContents();
    }

    private DispatcherQueueTimer Timer(TimeSpan interval, bool repeats, Action run)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = interval;
        timer.IsRepeating = repeats;
        timer.Tick += (_, _) => run();
        return timer;
    }

    // MARK: - Opening and closing

    /// <summary>From the shortcut: open ready to type, or close if it is already open.</summary>
    public void Toggle()
    {
        if (IsOpen && _isActive) Close(giveBackFocus: true);
        else Open(takeFocus: true);
    }

    /// <param name="takeFocus">Ready to type in, or only to be looked at and clicked.</param>
    /// <param name="fromTaskbar">
    /// Opened from the tray, the Start menu or the installer. What is in front
    /// then isn't the app you were in, and that is the one to go back to.
    /// </param>
    public void Open(bool takeFocus, bool fromTaskbar = false)
    {
        _peekTimer.Stop();
        _restTimer.Stop();
        if (_phase == Phase.Open)
        {
            if (takeFocus) TakeFocus();
            return;
        }

        var front = Native.GetForegroundWindow();
        if (fromTaskbar) _previousWindow = Native.AppBehind();
        else if (front != _hwnd) _previousWindow = front;
        OpenedAt = DateTimeOffset.Now;
        _phase = Phase.Open;
        _pointerHasBeenInside = false;

        Peek.Visibility = Visibility.Collapsed;
        Panel.Visibility = Visibility.Visible;
        FindScreen();
        SetClickThrough(false);
        _services.Screenshots.Sync();
        _services.Downloads.Refresh();
        PrepareToOpen();
        SetShape(open: false, animated: false);
        Place(_width, PanelHeight);
        Reveal();
        if (takeFocus) TakeFocus();
        SetShape(open: true, animated: true);
        _pointerTimer.Start();
    }

    public void Close(bool giveBackFocus)
    {
        if (_phase != Phase.Open) return;
        _phase = Phase.Closed;
        _pointerTimer.Stop();
        HidePreview();
        SetHints(false);

        // Focus goes back first, so a paste right after a copy lands where it should.
        var wasActive = _isActive;
        if (giveBackFocus && wasActive && _previousWindow != IntPtr.Zero) Native.SetForegroundWindow(_previousWindow);

        SetShape(open: false, animated: true, () =>
        {
            if (_phase != Phase.Closed) return;
            Conceal();
            HasClosed?.Invoke();
            FinishClosing();
            _restTimer.Start();
        });
    }

    private void TakeFocus()
    {
        Activate();
        Native.BringToFront(_hwnd);
        Search.Focus(FocusState.Programmatic);
        _ = MakeSureAsync();

        // Right after a slow start, Windows can leave the keyboard with the app
        // behind while the panel looks ready. What you type must land here.
        async Task MakeSureAsync()
        {
            foreach (var wait in new[] { 40, 120, 300 })
            {
                await Task.Delay(wait);
                if (!IsOpen || _openMenus > 0) return;
                if (Native.GetForegroundWindow() == _hwnd) continue;
                Native.BringToFront(_hwnd);
                Search.Focus(FocusState.Programmatic);
            }
        }
    }

    /// <summary>The panel hasn't been needed for a while: let go of what it drew.</summary>
    private void Rest()
    {
        if (_phase != Phase.Closed) return;
        LetGo();
        Pictures.Clear();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Native.EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
    }

    // MARK: - The window

    private void FindScreen()
    {
        Native.GetCursorPos(out var pointer);
        const uint Nearest = 2;
        var monitor = Native.MonitorFromPoint(pointer, Nearest);
        var info = new Native.MONITORINFO { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(monitor, ref info);
        _screen = info.Monitor;
        // A taskbar along the top keeps its place.
        _screen.Top = info.Work.Top;
        _scale = Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        // Three fifths of the screen, so there is always more desktop than panel.
        var screen = (_screen.Right - _screen.Left) / _scale;
        _width = Math.Floor(Math.Min(MaxWidth, Math.Max(screen * 0.62, Math.Min(620, screen - 24))));
    }

    private void Place(double width, double height)
    {
        int pixelWidth = (int)Math.Ceiling(width * _scale), pixelHeight = (int)Math.Ceiling(height * _scale);
        var x = _screen.Left + ((_screen.Right - _screen.Left - pixelWidth) / 2);
        // Crossing to a screen with another scale, the window is told to resize
        // itself on the way. The second pass has the last word.
        for (var pass = 0; pass < 2; pass++)
        {
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, _screen.Top, pixelWidth, pixelHeight, Native.SWP_NOACTIVATE);
            if (Native.GetWindowRect(_hwnd, out var now) && now.Left == x && now.Top == _screen.Top && now.Right - now.Left == pixelWidth && now.Bottom - now.Top == pixelHeight) return;
        }
    }

    private void Reveal() => AppWindow.Show(activateWindow: false);

    private void Conceal() => AppWindow.Hide();

    /// <summary>A confirmation is only to be seen: clicks go straight through it.</summary>
    private void SetClickThrough(bool on)
    {
        var style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        const long Through = Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE;
        style = on ? style | Through : style & ~Through;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style));
        const uint Alpha = 2;
        if (on) Native.SetLayeredWindowAttributes(_hwnd, 0, 255, Alpha);
    }

    // MARK: - Shape

    /// <summary>
    /// Opening is one movement: a sliver at the top of the screen growing into
    /// the panel, with the shoulders riding on its edges.
    /// </summary>
    private void SetShape(bool open, bool animated, Action? then = null)
    {
        var body = (float)(_width - (2 * Shoulder));
        var closed = body * 0.36f;
        float left = open ? 0 : closed, right = open ? body : body - closed, bottom = open ? (float)PanelHeight : 0;
        var contents = ElementCompositionPreview.GetElementVisual(Contents);

        if (!animated || !_system.AnimationsEnabled)
        {
            (_clip.Left, _clip.Top, _clip.Right, _clip.Bottom) = (left, 0, right, bottom);
            Translate(LeftShoulder, left);
            Translate(RightShoulder, right - body);
            contents.Opacity = open ? 1 : 0;
            LeftShoulder.Opacity = RightShoulder.Opacity = open || !animated ? 1 : 0;
            then?.Invoke();
            return;
        }

        var batch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        var time = TimeSpan.FromMilliseconds(open ? 280 : 170);
        var easing = open
            ? _compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1), new Vector2(0.3f, 1))
            : _compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0), new Vector2(0.7f, 0.2f));
        ScalarKeyFrameAnimation To(float value, TimeSpan? duration = null, TimeSpan? delay = null)
        {
            var animation = _compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(1, value, easing);
            animation.Duration = duration ?? time;
            if (delay is { } wait) animation.DelayTime = wait;
            return animation;
        }
        _clip.StartAnimation(nameof(RectangleClip.Left), To(left));
        _clip.StartAnimation(nameof(RectangleClip.Right), To(right));
        _clip.StartAnimation(nameof(RectangleClip.Bottom), To(bottom));
        ElementCompositionPreview.GetElementVisual(LeftShoulder).StartAnimation("Translation.X", To(left));
        ElementCompositionPreview.GetElementVisual(RightShoulder).StartAnimation("Translation.X", To(right - body));
        contents.StartAnimation(nameof(Visual.Opacity), open ? To(1, TimeSpan.FromMilliseconds(180), TimeSpan.FromMilliseconds(50)) : To(0, TimeSpan.FromMilliseconds(90)));
        batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() => then?.Invoke());
        batch.End();
    }

    private static void Translate(UIElement element, float x) =>
        ElementCompositionPreview.GetElementVisual(element).Properties.InsertVector3("Translation", new Vector3(x, 0, 0));

    // MARK: - Knowing when to go

    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        _isActive = e.WindowActivationState != WindowActivationState.Deactivated;
        // Clicking anywhere else means "done".
        if (!_isActive && IsOpen && !_isDragging && _openMenus == 0) Close(giveBackFocus: false);
    }

    /// <summary>Runs only while the panel is open. Opened by the pointer, it leaves with the pointer.</summary>
    private void CheckPointer()
    {
        if (!IsOpen || _isDragging || _openMenus > 0) return;
        var isInside = PointerIsInside();
        if (isInside)
        {
            _pointerHasBeenInside = true;
            _outsideSince = default;
            return;
        }

        const int Left = 1, Right = 2;
        var isPressed = (Native.GetAsyncKeyState(Left) & 0x8000) != 0 || (Native.GetAsyncKeyState(Right) & 0x8000) != 0;
        if (_isActive) return;
        if (isPressed)
        {
            Close(giveBackFocus: false);
            return;
        }
        if (!_pointerHasBeenInside) return;
        if (_outsideSince == default) _outsideSince = DateTimeOffset.Now;
        else if (DateTimeOffset.Now - _outsideSince > TimeSpan.FromMilliseconds(220)) Close(giveBackFocus: false);
    }

    private bool PointerIsInside()
    {
        Native.GetCursorPos(out var at);
        var (position, size) = (AppWindow.Position, AppWindow.Size);
        const int Slack = 6;
        return at.X >= position.X - Slack && at.X <= position.X + size.Width + Slack && at.Y >= position.Y - Slack && at.Y <= position.Y + size.Height + Slack;
    }

    // MARK: - The confirmation

    /// <summary>A small black tab drops from the top of the screen for a moment, to say a copy was kept.</summary>
    internal async void ShowPeek(string label, string glyph, Microsoft.UI.Xaml.Media.Brush? color, Func<Task<Microsoft.UI.Xaml.Media.ImageSource?>>? picture)
    {
        if (_phase == Phase.Open || Native.SomethingIsFullScreen) return;

        PeekLabel.Text = label;
        PeekGlyph.Text = color is null ? glyph : string.Empty;
        ((Grid)PeekGlyph.Parent).Background = color ?? Paint.Control;
        PeekPicture.Source = null;

        if (_phase == Phase.Closed)
        {
            _phase = Phase.Peek;
            Panel.Visibility = Visibility.Collapsed;
            Peek.Visibility = Visibility.Visible;
            FindScreen();
            SetClickThrough(true);
            Place(PeekWidth, PeekHeight);
            SlidePeek(-(float)PeekHeight, animated: false);
            Reveal();
            SlidePeek(0, animated: true);
        }
        _peekTimer.Stop();
        _peekTimer.Start();
        if (picture is not null && await picture() is { } image && _phase == Phase.Peek && PeekLabel.Text == label) PeekPicture.Source = image;
    }

    private void EndPeek()
    {
        if (_phase != Phase.Peek) return;
        SlidePeek(-(float)PeekHeight, animated: true, () =>
        {
            if (_phase != Phase.Peek) return;
            _phase = Phase.Closed;
            Conceal();
            _restTimer.Start();
        });
    }

    private void SlidePeek(float y, bool animated, Action? then = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(Peek);
        if (!animated || !_system.AnimationsEnabled)
        {
            visual.Properties.InsertVector3("Translation", new Vector3(0, y, 0));
            then?.Invoke();
            return;
        }
        var batch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        var slide = _compositor.CreateScalarKeyFrameAnimation();
        slide.InsertKeyFrame(1, y, _compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1), new Vector2(0.3f, 1)));
        slide.Duration = TimeSpan.FromMilliseconds(y == 0 ? 260 : 200);
        visual.StartAnimation("Translation.Y", slide);
        batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() => then?.Invoke());
        batch.End();
    }
}
