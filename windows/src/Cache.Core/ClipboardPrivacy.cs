using System.Runtime.InteropServices;
using Cache.Core.Interop;

namespace Cache.Core;

/// <summary>
/// The password guard — the Windows counterpart of the macOS concealed-type
/// check. Without it the history would be a plaintext password log.
///
/// Apps ask not to be recorded by adding a named format beside their data:
///
/// <list type="bullet">
///   <item><c>ExcludeClipboardContentFromMonitorProcessing</c> and
///   <c>Clipboard Viewer Ignore</c> — their presence is the whole message.
///   Password managers set them.</item>
///   <item><c>CanIncludeInClipboardHistory</c> — a DWORD; 0 means "keep this
///   out of clipboard history", which is what Cache is.</item>
///   <item><c>CanUploadToCloudClipboard</c> — about sync, honoured anyway: an
///   app that refuses it is saying the content is sensitive.</item>
/// </list>
///
/// Checked while the clipboard is held open, in the same breath as reading it,
/// so nothing can be swapped in between the check and the read.
/// </summary>
internal static class ClipboardPrivacy
{
    // The same name gives the same id for the whole session, so these are looked up once.
    private static readonly uint ExcludeFromMonitors = Win32.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint ViewerIgnore = Win32.RegisterClipboardFormat("Clipboard Viewer Ignore");
    private static readonly uint CanIncludeInHistory = Win32.RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint CanUploadToCloud = Win32.RegisterClipboardFormat("CanUploadToCloudClipboard");

    /// <summary>True when the copying app asked not to be recorded. The clipboard must be open.</summary>
    internal static bool ShouldSkip()
    {
        if (Win32.IsClipboardFormatAvailable(ExcludeFromMonitors) || Win32.IsClipboardFormatAvailable(ViewerIgnore)) return true;
        return Refuses(CanIncludeInHistory) || Refuses(CanUploadToCloud);
    }

    /// <summary>
    /// Fails closed: a flag that is there but can't be read counts as a
    /// refusal. Losing a clip is a far cheaper mistake than saving a password.
    /// </summary>
    private static bool Refuses(uint format)
    {
        if (!Win32.IsClipboardFormatAvailable(format)) return false;

        var handle = Win32.GetClipboardData(format);
        if (handle == IntPtr.Zero || (ulong)Win32.GlobalSize(handle) < sizeof(uint)) return true;

        var pointer = Win32.GlobalLock(handle);
        if (pointer == IntPtr.Zero) return true;
        try { return Marshal.ReadInt32(pointer) == 0; }
        finally { Win32.GlobalUnlock(handle); }
    }
}

/// <summary>
/// Holds the clipboard open. Only one app may at a time, and the one that just
/// wrote is often still holding it, so this retries briefly before giving up.
/// </summary>
internal readonly struct ClipboardLock : IDisposable
{
    public bool IsOpen { get; }

    private ClipboardLock(bool isOpen) => IsOpen = isOpen;

    public static ClipboardLock Acquire(IntPtr owner = default, int attempts = 20, int delayMs = 25)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (Win32.OpenClipboard(owner)) return new ClipboardLock(true);
            Thread.Sleep(delayMs);
        }
        return new ClipboardLock(false);
    }

    public void Dispose()
    {
        if (IsOpen) Win32.CloseClipboard();
    }
}
