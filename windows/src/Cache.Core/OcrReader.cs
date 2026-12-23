using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Cache.Core;

/// <summary>
/// Reads the text in a picture with the recogniser built into Windows. Nothing
/// leaves the PC. Runs in a process of its own — see <see cref="OcrService"/>.
/// </summary>
public static class OcrReader
{
    public const int NoLanguage = 3;

    /// <summary>Small interface text reads far better when it is enlarged first.</summary>
    private const double Enlarge = 2.0;

    public static bool IsAvailable => OcrEngine.TryCreateFromUserProfileLanguages() is not null;

    /// <summary>Null when Windows has no recognition language installed.</summary>
    public static async Task<string?> ReadAsync(string path)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null) return null;

        using var file = ImageIngest.OpenShared(path);
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        var longest = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        // Not past 4,800 pixels: beyond that it is slower and no more accurate.
        var limit = Math.Min(OcrEngine.MaxImageDimension, 4_800u);
        var scale = Math.Min(Enlarge, (double)limit / longest);
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Cubic,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var result = await engine.RecognizeAsync(bitmap);
        return string.Join('\n', result.Lines.Select(line => line.Text));
    }
}
