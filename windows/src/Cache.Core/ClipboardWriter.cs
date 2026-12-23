using System.Runtime.InteropServices;
using System.Text;
using Cache.Core.Interop;

namespace Cache.Core;

/// <summary>Puts a clip back on the clipboard, marked as Cache's own so it isn't filed again.</summary>
public static class ClipboardWriter
{
    private static readonly uint DropEffectFormat = Win32.RegisterClipboardFormat("Preferred DropEffect");

    public static bool WriteText(string text) =>
        Write((Win32.CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + '\0')));

    /// <summary>Both flavours: PNG keeps transparency, and the plain bitmap is what older apps read.</summary>
    public static bool WriteImage(byte[]? png, byte[] dib) =>
        png is null ? Write((Win32.CF_DIB, dib)) : Write((ClipboardReader.PngFormat, png), (Win32.CF_DIB, dib));

    /// <summary>The files themselves, so they paste into a folder, a chat or an email.</summary>
    public static bool WriteFiles(IEnumerable<string> paths)
    {
        // DROPFILES: a 20-byte header, then the paths, each ending in a null, then one more.
        var list = Encoding.Unicode.GetBytes(string.Join('\0', paths) + "\0\0");
        var block = new byte[20 + list.Length];
        BitConverter.TryWriteBytes(block.AsSpan(0), 20);
        BitConverter.TryWriteBytes(block.AsSpan(16), 1);
        list.CopyTo(block, 20);
        return Write((Win32.CF_HDROP, block), (DropEffectFormat, BitConverter.GetBytes(1)));
    }

    private static bool Write(params (uint Format, byte[] Data)[] items)
    {
        using var clipboard = ClipboardLock.Acquire();
        if (!clipboard.IsOpen || !Win32.EmptyClipboard()) return false;

        // The mark goes on first: once it is there, a listener that looks
        // early still knows whose copy this is.
        Put(ClipboardReader.SelfCopyFormat, [1]);
        var wrote = false;
        foreach (var (format, data) in items) wrote |= Put(format, data);
        return wrote;
    }

    private static bool Put(uint format, byte[] data)
    {
        var memory = Win32.GlobalAlloc(Win32.GMEM_MOVEABLE, (UIntPtr)data.Length);
        if (memory == IntPtr.Zero) return false;

        var pointer = Win32.GlobalLock(memory);
        if (pointer != IntPtr.Zero)
        {
            Marshal.Copy(data, 0, pointer, data.Length);
            Win32.GlobalUnlock(memory);
            if (Win32.SetClipboardData(format, memory) != IntPtr.Zero) return true;
        }
        Win32.GlobalFree(memory);
        return false;
    }
}
