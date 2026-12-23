using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Cache.Core;

/// <summary>The files behind a new image clip, ready to be inserted.</summary>
public sealed record StoredImage(string ImageFilename, string ThumbnailFilename, int PixelWidth, int PixelHeight, long ByteSize);

/// <summary>
/// Turns a copied image or a screenshot into stored files. Everything here runs
/// off the UI thread, and the codecs are Windows' own.
/// </summary>
public static class ImageIngest
{
    /// <summary>Longest edge of a thumbnail: enough to fill a card crisply on a high-DPI screen.</summary>
    public const uint ThumbnailEdge = 480;

    /// <summary>Pixels off the clipboard. PNG is kept byte for byte; a bitmap, large and uncompressed, becomes a PNG.</summary>
    public static async Task<StoredImage?> StoreClipboardAsync(byte[] data, bool isPng)
    {
        var id = NewName();
        var destination = Path.Combine(FileStorage.Clips, id + ".png");
        try
        {
            if (isPng)
            {
                await File.WriteAllBytesAsync(destination, data).ConfigureAwait(false);
            }
            else
            {
                var bmp = WithFileHeader(data);
                if (bmp is null) return null;
                await EncodeAsPngAsync(bmp, destination).ConfigureAwait(false);
            }
            return await FinishAsync(destination, id).ConfigureAwait(false);
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            FileStorage.Delete(destination);
            return null;
        }
    }

    /// <summary>A screenshot, or any picture file, copied as it is.</summary>
    public static async Task<StoredImage?> StoreFileAsync(string source)
    {
        var id = NewName();
        var destination = Path.Combine(FileStorage.Clips, id + Path.GetExtension(source).ToLowerInvariant());
        try
        {
            using (var from = OpenShared(source))
            using (var to = File.Create(destination))
            {
                await from.CopyToAsync(to).ConfigureAwait(false);
            }
            return await FinishAsync(destination, id).ConfigureAwait(false);
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            FileStorage.Delete(destination);
            return null;
        }
    }

    /// <summary>
    /// True when two files hold the same pixels. Windows puts a screenshot on
    /// the clipboard and saves it to a folder too; this is how the two are
    /// recognised as one moment.
    /// </summary>
    public static async Task<bool> SamePictureAsync(string first, string second)
    {
        try
        {
            var a = await PixelsAsync(first, BitmapAlphaMode.Ignore).ConfigureAwait(false);
            var b = await PixelsAsync(second, BitmapAlphaMode.Ignore).ConfigureAwait(false);
            if (a.Width != b.Width || a.Height != b.Height || a.Bytes.Length != b.Bytes.Length) return false;
            for (var i = 0; i < a.Bytes.Length; i += 4)
            {
                // The fourth byte is unused here, and its value means nothing.
                if (a.Bytes[i] != b.Bytes[i] || a.Bytes[i + 1] != b.Bytes[i + 1] || a.Bytes[i + 2] != b.Bytes[i + 2]) return false;
            }
            return true;
        }
        catch (Exception e) when (IsUnreadable(e)) { return false; }
    }

    /// <summary>A stored picture in the two flavours apps paste: PNG bytes, and a plain bitmap on white.</summary>
    public static async Task<(byte[] Png, byte[] Dib)?> ForClipboardAsync(string path)
    {
        try
        {
            var (bytes, width, height) = await PixelsAsync(path, BitmapAlphaMode.Premultiplied).ConfigureAwait(false);
            byte[] png;
            if (Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            {
                png = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            }
            else
            {
                using var stream = new InMemoryRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, bytes);
                await encoder.FlushAsync();
                png = await ReadAllAsync(stream).ConfigureAwait(false);
            }
            return (png, ToDib(bytes, width, height));
        }
        catch (Exception e) when (IsUnreadable(e)) { return null; }
    }

    // MARK: - Work

    /// <summary>A name that still makes sense when the picture is dragged into a folder of yours.</summary>
    private static string NewName() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Image {DateTime.Now:yyyy-MM-dd HH.mm.ss} {Guid.NewGuid().ToString("N")[..6]}");

    /// <summary>
    /// Thumbnail and measurements. An unreadable picture throws, and the
    /// caller removes it, so a half-written file never becomes a clip.
    /// </summary>
    private static async Task<StoredImage> FinishAsync(string path, string id)
    {
        var thumbnail = id + "-thumb.png";
        using var file = OpenShared(path);
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        uint width = decoder.OrientedPixelWidth, height = decoder.OrientedPixelHeight;

        var scale = Math.Min(1.0, (double)ThumbnailEdge / Math.Max(width, height));
        var transform = new BitmapTransform
        {
            // The transform is applied before the rotation, so it takes the stored size.
            ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var small = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);

        using (var output = File.Create(Path.Combine(FileStorage.Clips, thumbnail)))
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output.AsRandomAccessStream());
            encoder.SetSoftwareBitmap(small);
            await encoder.FlushAsync();
        }
        return new StoredImage(Path.GetFileName(path), thumbnail, (int)width, (int)height, new FileInfo(path).Length);
    }

    private static async Task EncodeAsPngAsync(byte[] bmp, string destination)
    {
        using var source = new MemoryStream(bmp, writable: false);
        var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.BmpDecoderId, source.AsRandomAccessStream());
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        using var output = File.Create(destination);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output.AsRandomAccessStream());
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
    }

    private static async Task<(byte[] Bytes, int Width, int Height)> PixelsAsync(string path, BitmapAlphaMode alpha)
    {
        using var file = OpenShared(path);
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, alpha, new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        return (data.DetachPixelData(), (int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
    }

    private static async Task<byte[]> ReadAllAsync(InMemoryRandomAccessStream stream)
    {
        stream.Seek(0);
        var bytes = new byte[stream.Size];
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    /// <summary>24-bit, bottom row first: the one bitmap every app since Windows 3 can read. Transparency lands on white.</summary>
    internal static byte[] ToDib(byte[] premultiplied, int width, int height)
    {
        var stride = ((width * 3) + 3) / 4 * 4;
        var dib = new byte[40 + (stride * height)];
        BitConverter.TryWriteBytes(dib.AsSpan(0), 40);
        BitConverter.TryWriteBytes(dib.AsSpan(4), width);
        BitConverter.TryWriteBytes(dib.AsSpan(8), height);
        BitConverter.TryWriteBytes(dib.AsSpan(12), (short)1);
        BitConverter.TryWriteBytes(dib.AsSpan(14), (short)24);
        BitConverter.TryWriteBytes(dib.AsSpan(20), stride * height);

        for (var y = 0; y < height; y++)
        {
            var from = y * width * 4;
            var to = 40 + ((height - 1 - y) * stride);
            for (var x = 0; x < width; x++, from += 4, to += 3)
            {
                var white = 255 - premultiplied[from + 3];
                dib[to] = (byte)Math.Min(255, premultiplied[from] + white);
                dib[to + 1] = (byte)Math.Min(255, premultiplied[from + 1] + white);
                dib[to + 2] = (byte)Math.Min(255, premultiplied[from + 2] + white);
            }
        }
        return dib;
    }

    /// <summary>
    /// A clipboard bitmap is a .bmp file without its first 14 bytes. This adds
    /// them, which means working out where the pixels start.
    /// </summary>
    internal static byte[]? WithFileHeader(byte[] dib)
    {
        if (dib.Length < 40) return null;
        var headerSize = BitConverter.ToInt32(dib, 0);
        var bitCount = BitConverter.ToInt16(dib, 14);
        var compression = BitConverter.ToInt32(dib, 16);
        var colorsUsed = BitConverter.ToInt32(dib, 32);
        if (headerSize < 40 || headerSize > dib.Length || colorsUsed is < 0 or > 256) return null;

        const int BitFields = 3, AlphaBitFields = 6;
        var masks = headerSize == 40 ? compression switch { BitFields => 12, AlphaBitFields => 16, _ => 0 } : 0;
        var palette = bitCount <= 8 ? (colorsUsed == 0 ? 1 << bitCount : colorsUsed) * 4 : 0;
        var offset = 14 + headerSize + masks + palette;
        if (offset >= dib.Length + 14) return null;

        var bmp = new byte[14 + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmp.AsSpan(2), bmp.Length);
        BitConverter.TryWriteBytes(bmp.AsSpan(10), offset);
        dib.CopyTo(bmp, 14);
        return bmp;
    }

    internal static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>The codecs report a bad picture as a plain COM error, and a busy one as an I/O error.</summary>
    internal static bool IsUnreadable(Exception e) =>
        e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException or OutOfMemoryException or NotSupportedException;
}
