using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Cache.App;

/// <summary>Nothing behind the window's content but the desktop, so the panel can have the notch's shape instead of a window's.</summary>
internal sealed partial class TransparentBackdrop : SystemBackdrop
{
    private static Windows.UI.Composition.Compositor? _compositor;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        Native.EnsureSystemDispatcherQueue();
        _compositor ??= new Windows.UI.Composition.Compositor();
        target.SystemBackdrop = _compositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 255, 255, 255));
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        target.SystemBackdrop = null;
        base.OnTargetDisconnected(target);
    }

    /// <summary>Takes off everything Windows adds to a window: frame, border, rounded corners, and the solid colour painted before content.</summary>
    public static void Strip(IntPtr hwnd, Native.SubclassProc procedure)
    {
        var style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64();
        style = (style & ~(Native.WS_CAPTION | Native.WS_THICKFRAME | Native.WS_SYSMENU)) | Native.WS_POPUP;
        Native.SetWindowLongPtr(hwnd, Native.GWL_STYLE, new IntPtr(style));
        var extra = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(extra | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST));

        const uint CornerPreference = 33, BorderColor = 34, DoNotRound = 1, NoColor = 0xFFFFFFFE;
        _ = Native.DwmSetWindowAttribute(hwnd, CornerPreference, DoNotRound, sizeof(uint));
        _ = Native.DwmSetWindowAttribute(hwnd, BorderColor, NoColor, sizeof(uint));

        // An empty blur region is the documented way to ask for a window with real transparency.
        const uint Enable = 1, BlurRegion = 2;
        var region = Native.CreateRectRgn(-2, -2, -1, -1);
        _ = Native.DwmEnableBlurBehindWindow(hwnd, new Native.DWM_BLURBEHIND { Flags = Enable | BlurRegion, Enable = true, Region = region });
        Native.DeleteObject(region);

        Native.SetWindowSubclass(hwnd, procedure, 1, 0);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
    }
}
