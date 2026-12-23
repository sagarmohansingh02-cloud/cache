using System.Diagnostics;
using Cache.Core.Interop;

namespace Cache.Core;

/// <summary>Who copied. The clipboard's owner when it has one, else the window in front.</summary>
public static class SourceAppFinder
{
    /// <summary>
    /// Whose copied pictures are screenshots. Explorer is one of them: it puts
    /// Win+PrtScn on the clipboard, and picture files copied in it arrive as files.
    /// </summary>
    private static readonly HashSet<string> ScreenshotTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "SnippingTool", "ScreenClippingHost", "ScreenSketch", "ShareX", "Greenshot", "Lightshot", "Flameshot", "PicPick", "Snagit32", "SnagitCapture",
    };

    public static bool IsScreenshotTool(SourceApp? app) =>
        app?.Path is { } path && ScreenshotTools.Contains(Path.GetFileNameWithoutExtension(path));

    /// <summary>False after Print Screen, which copies without any window owning the clipboard.</summary>
    public static bool ClipboardHasOwner => Win32.GetClipboardOwner() != IntPtr.Zero;

    public static SourceApp? Current()
    {
        var owner = FromWindow(Win32.GetClipboardOwner());
        // Some apps copy through a helper that isn't one people would name.
        return owner is { Name: not null } ? owner : FromWindow(Win32.GetForegroundWindow());
    }

    internal static SourceApp? FromWindow(IntPtr window)
    {
        if (window == IntPtr.Zero) return null;
        _ = Win32.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0) return null;

        var path = PathOf(processId);
        return path is null ? null : new SourceApp(NameOf(path), path);
    }

    private static string? PathOf(uint processId)
    {
        var process = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            return Win32.QueryFullProcessImageName(process, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally { Win32.CloseHandle(process); }
    }

    /// <summary>"Google Chrome" rather than "chrome": the description the app ships with.</summary>
    public static string? NameOf(string path)
    {
        var fallback = Path.GetFileNameWithoutExtension(path);
        if (fallback.Equals("svchost", StringComparison.OrdinalIgnoreCase) || fallback.Equals("rdpclip", StringComparison.OrdinalIgnoreCase)) return null;
        if (fallback.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            return string.IsNullOrEmpty(description) || description.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? fallback : description;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return fallback; }
    }
}
