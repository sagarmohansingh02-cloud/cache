using System.Runtime.InteropServices;
using Cache.Core.Interop;

namespace Cache.Core;

/// <summary>What was on the clipboard, already copied out of it.</summary>
public sealed record ClipboardContent(ClipKind Kind, string? Text, byte[]? Image, bool ImageIsPng);

/// <summary>Reads one copy off the clipboard, after the privacy check and under the same lock.</summary>
public static class ClipboardReader
{
    /// <summary>Set on everything Cache writes, so it never files its own copies.</summary>
    internal static readonly uint SelfCopyFormat = Win32.RegisterClipboardFormat("Cache Self Copy");

    internal static readonly uint PngFormat = Win32.RegisterClipboardFormat("PNG");
    private static readonly uint RichTextFormat = Win32.RegisterClipboardFormat("Rich Text Format");

    /// <summary>Guards against a broken or hostile size: nobody copies half a gigabyte on purpose.</summary>
    private const ulong MaxBytes = 512UL * 1024 * 1024;

    /// <summary>
    /// Returns null when there is nothing to file: an empty clipboard, one of
    /// Cache's own copies, a copy marked private, or a kind the user never saves.
    /// </summary>
    public static ClipboardContent? Read(IReadOnlySet<ClipKind>? ignoredKinds = null)
    {
        using var clipboard = ClipboardLock.Acquire();
        if (!clipboard.IsOpen) return null;
        if (Win32.IsClipboardFormatAvailable(SelfCopyFormat) || ClipboardPrivacy.ShouldSkip()) return null;

        bool Ignores(ClipKind kind) => ignoredKinds?.Contains(kind) == true;

        // Most specific first: copied files are also offered as text.
        if (Win32.IsClipboardFormatAvailable(Win32.CF_HDROP))
        {
            var files = ReadFiles();
            return files.Count == 0 || Ignores(ClipKind.File) ? null : new ClipboardContent(ClipKind.File, string.Join('\n', files), null, false);
        }

        var hasPng = Win32.IsClipboardFormatAvailable(PngFormat);
        var hasImage = hasPng || Win32.IsClipboardFormatAvailable(Win32.CF_DIBV5) || Win32.IsClipboardFormatAvailable(Win32.CF_DIB);
        var text = Win32.IsClipboardFormatAvailable(Win32.CF_UNICODETEXT) ? ReadText() : null;
        var hasText = !string.IsNullOrWhiteSpace(text);

        // Office puts a picture of the selection beside the text. With rich
        // text on offer, the text is what was copied.
        if (hasImage && !(hasText && Win32.IsClipboardFormatAvailable(RichTextFormat)))
        {
            if (Ignores(ClipKind.Image)) return null;
            if (hasPng && ReadBytes(PngFormat) is { Length: > 0 } png) return new ClipboardContent(ClipKind.Image, null, png, true);
            // The system makes either DIB from the other. The plain one comes
            // first: apps disagree about where V5's pixels start.
            var dib = ReadBytes(Win32.CF_DIB) ?? ReadBytes(Win32.CF_DIBV5);
            if (dib is { Length: > 0 }) return new ClipboardContent(ClipKind.Image, null, dib, false);
        }

        if (!hasText) return null;
        var kind = ClipKindDetector.Detect(text!);
        return Ignores(kind) ? null : new ClipboardContent(kind, text, null, false);
    }

    private static string? ReadText()
    {
        var bytes = ReadBytes(Win32.CF_UNICODETEXT);
        if (bytes is null) return null;
        // The block is often larger than the text; it ends at the first null.
        var characters = MemoryMarshal.Cast<byte, char>(bytes);
        var end = characters.IndexOf('\0');
        return new string(end < 0 ? characters : characters[..end]);
    }

    private static List<string> ReadFiles()
    {
        var files = new List<string>();
        var drop = Win32.GetClipboardData(Win32.CF_HDROP);
        if (drop == IntPtr.Zero) return files;

        var count = Win32.DragQueryFile(drop, uint.MaxValue, null, 0);
        for (uint i = 0; i < count; i++)
        {
            var length = Win32.DragQueryFile(drop, i, null, 0);
            if (length == 0) continue;
            var buffer = new char[length + 1];
            var written = Win32.DragQueryFile(drop, i, buffer, (uint)buffer.Length);
            files.Add(new string(buffer, 0, (int)written));
        }
        return files;
    }

    private static byte[]? ReadBytes(uint format)
    {
        var handle = Win32.GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        var size = (ulong)Win32.GlobalSize(handle);
        if (size is 0 or > MaxBytes) return null;

        var pointer = Win32.GlobalLock(handle);
        if (pointer == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { Win32.GlobalUnlock(handle); }
    }
}
