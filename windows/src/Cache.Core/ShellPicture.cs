using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Cache.Core.Interop;

namespace Cache.Core;

/// <summary>A picture as raw pixels: BGRA, premultiplied, top row first.</summary>
public sealed record PixelPicture(byte[] Bytes, int Width, int Height);

/// <summary>
/// The pictures File Explorer would show: an app's icon, a file's icon, or a
/// real thumbnail of a photo, a video or a PDF.
/// </summary>
public static class ShellPicture
{
    private const uint BiggerSizeOk = 0x01, IconOnly = 0x04, ThumbnailOnly = 0x08;

    /// <summary>Some thumbnail handlers insist on an old-style COM thread, so all of this runs on one, made on first use.</summary>
    private static readonly Lazy<BlockingCollection<Action>> Worker = new(() =>
    {
        var work = new BlockingCollection<Action>();
        var thread = new Thread(() => { foreach (var item in work.GetConsumingEnumerable()) item(); })
        {
            IsBackground = true,
            Name = "Cache shell pictures",
            Priority = ThreadPriority.BelowNormal,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return work;
    });

    public static Task<PixelPicture?> IconAsync(string path, int size) => RunAsync(() => Get(path, size, IconOnly | BiggerSizeOk));

    /// <summary>Null when the file has no picture of its own, so the caller can show its icon instead.</summary>
    public static Task<PixelPicture?> ThumbnailAsync(string path, int size) => RunAsync(() => Get(path, size, ThumbnailOnly | BiggerSizeOk));

    private static Task<PixelPicture?> RunAsync(Func<PixelPicture?> read)
    {
        var result = new TaskCompletionSource<PixelPicture?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Worker.Value.Add(() =>
        {
            try { result.SetResult(read()); }
            catch (Exception e) when (e is COMException or InvalidCastException or IOException or ArgumentException or UnauthorizedAccessException)
            {
                result.SetResult(null);
            }
        });
        return result.Task;
    }

    private static PixelPicture? Get(string path, int size, uint flags)
    {
        var id = typeof(Win32.IShellItemImageFactory).GUID;
        if (Win32.SHCreateItemFromParsingName(path, IntPtr.Zero, id, out var item) != 0 || item is null) return null;
        var bitmap = IntPtr.Zero;
        try
        {
            return item.GetImage(new Win32.SIZE { Width = size, Height = size }, flags, out bitmap) == 0 ? Pixels(bitmap) : null;
        }
        finally
        {
            if (bitmap != IntPtr.Zero) Win32.DeleteObject(bitmap);
            Marshal.ReleaseComObject(item);
        }
    }

    private static PixelPicture? Pixels(IntPtr bitmap)
    {
        if (Win32.GetObject(bitmap, Marshal.SizeOf<Win32.BITMAP>(), out var about) == 0) return null;
        int width = about.Width, height = Math.Abs(about.Height);
        if (width <= 0 || height <= 0) return null;

        var info = new Win32.BITMAPINFOHEADER
        {
            Size = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
            Width = width,
            Height = -height, // Top row first.
            Planes = 1,
            BitCount = 32,
        };
        var bytes = new byte[width * height * 4];
        var hdc = Win32.GetDC(IntPtr.Zero);
        try
        {
            if (Win32.GetDIBits(hdc, bitmap, 0, (uint)height, bytes, ref info, 0) == 0) return null;
        }
        finally { _ = Win32.ReleaseDC(IntPtr.Zero, hdc); }

        // Pictures without transparency can come back with an alpha of zero throughout.
        var hasAlpha = false;
        for (var i = 3; i < bytes.Length && !hasAlpha; i += 4) hasAlpha = bytes[i] != 0;
        if (!hasAlpha)
        {
            for (var i = 3; i < bytes.Length; i += 4) bytes[i] = 255;
        }
        return new PixelPicture(bytes, width, height);
    }
}
