using System.Runtime.InteropServices.WindowsRuntime;
using Cache.Core;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Cache.App;

/// <summary>
/// Pictures for cards, kept while they are likely to be needed again, so
/// scrolling back never flashes an empty card. UI thread only.
/// </summary>
internal static class Pictures
{
    private const int Capacity = 160;

    private static readonly Dictionary<string, ImageSource?> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> Order = new();
    private static readonly Dictionary<string, Task<ImageSource?>> Loading = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when this picture has been looked up already — it may still have turned out to have none.</summary>
    public static bool TryGet(string key, out ImageSource? picture) => Known.TryGetValue(key, out picture);

    /// <summary>A picture file of Cache's own.</summary>
    public static Task<ImageSource?> FileAsync(string path) => Once(path, async () =>
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            return bitmap;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    });

    public static string IconKey(string path, int size) => $"icon:{size}:{path}";
    public static string ThumbnailKey(string path) => $"thumb:{path}";

    public static Task<ImageSource?> IconAsync(string path, int size) =>
        Once(IconKey(path, size), async () => Draw(await ShellPicture.IconAsync(path, size)));

    /// <summary>What File Explorer would draw for the file: a photo, the first page, a frame of the video.</summary>
    public static Task<ImageSource?> ThumbnailAsync(string path) =>
        Once(ThumbnailKey(path), async () => Draw(await ShellPicture.ThumbnailAsync(path, 480)));

    public static void Forget(string key) => Known.Remove(key);

    /// <summary>After the panel has been closed a while. Only the memory goes; the files are still there.</summary>
    public static void Clear()
    {
        Known.Clear();
        Order.Clear();
    }

    private static WriteableBitmap? Draw(PixelPicture? pixels)
    {
        if (pixels is null) return null;
        var bitmap = new WriteableBitmap(pixels.Width, pixels.Height);
        pixels.Bytes.CopyTo(0, bitmap.PixelBuffer, 0, pixels.Bytes.Length);
        bitmap.Invalidate();
        return bitmap;
    }

    private static Task<ImageSource?> Once(string key, Func<Task<ImageSource?>> load)
    {
        if (Known.TryGetValue(key, out var known)) return Task.FromResult(known);
        if (Loading.TryGetValue(key, out var running)) return running;
        var task = LoadAsync(key, load);
        if (!task.IsCompleted) Loading[key] = task;
        return task;
    }

    private static async Task<ImageSource?> LoadAsync(string key, Func<Task<ImageSource?>> load)
    {
        try
        {
            var picture = await load();
            if (Known.TryAdd(key, picture)) Order.Enqueue(key);
            while (Order.Count > Capacity) Known.Remove(Order.Dequeue());
            return picture;
        }
        finally { Loading.Remove(key); }
    }
}
