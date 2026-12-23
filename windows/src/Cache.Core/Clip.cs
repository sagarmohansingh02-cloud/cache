using System.Globalization;

namespace Cache.Core;

/// <summary>
/// One thing you copied, or one screenshot you took. The same shape as the
/// macOS app's <c>Clip</c>, name for name.
/// </summary>
public sealed class Clip
{
    /// <summary>
    /// How much of a clip's text is kept in memory. A multi-megabyte paste is
    /// stored whole, but only its head is held for cards and search; the rest
    /// is read back when the clip is copied or previewed.
    /// </summary>
    public const int HeadLength = 20_000;

    public required Guid Id { get; init; }
    public required DateTimeOffset CreatedAt { get; set; }
    public required ClipKind Kind { get; init; }

    /// <summary>The copied text, a colour, or newline-separated file paths. The head only, when the clip is long.</summary>
    public string? Text { get; set; }

    /// <summary>Length of the whole text, which may be more than <see cref="Text"/> holds.</summary>
    public int TextLength { get; set; }

    /// <summary>Image bytes live on disk; the database only holds their filenames.</summary>
    public string? ImageFilename { get; set; }
    public string? ThumbnailFilename { get; set; }

    /// <summary>Text found in an image. Empty means "looked, found nothing"; null means "not looked at yet".</summary>
    public string? OcrText { get; set; }

    public string? SourceAppName { get; set; }

    /// <summary>The path of the app's executable, which is also where its icon comes from.</summary>
    public string? SourceAppPath { get; set; }

    /// <summary>Starred. Starred clips survive the history limit and Clear History.</summary>
    public bool IsPinned { get; set; }

    /// <summary>The collection this clip is filed in, if any.</summary>
    public string? Category { get; set; }

    public int? PixelWidth { get; set; }
    public int? PixelHeight { get; set; }
    public long? ByteSize { get; set; }

    /// <summary>Where a screenshot was saved, so dragging it out uses its real name.</summary>
    public string? OriginalPath { get; set; }

    public bool IsScreenshot { get; set; }

    // MARK: - Reading a clip

    public bool IsTruncated => TextLength > (Text?.Length ?? 0);

    /// <summary>A bounded slice for cards. Laying out a huge paste to show four lines of it is what makes a strip stutter.</summary>
    public string PreviewText
    {
        get
        {
            var raw = Text ?? string.Empty;
            return (raw.Length > 600 ? raw[..600] : raw).Trim();
        }
    }

    public IReadOnlyList<string> FilePaths => Kind == ClipKind.File
        ? (Text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        : [];

    public Uri? Link => Kind == ClipKind.Link && Uri.TryCreate(Text?.Trim(), UriKind.Absolute, out var uri) ? uri : null;

    /// <summary>The one picture behind a copied file, when that is what it is.</summary>
    public string? CardImageFilePath
    {
        get
        {
            var paths = FilePaths;
            return paths.Count == 1 && FileTypes.IsImage(paths[0]) ? paths[0] : null;
        }
    }

    public string? SizeLabel => ByteSize is > 0 ? ByteLabel.Format(ByteSize.Value) : null;

    public string? DimensionsLabel => PixelWidth is > 0 && PixelHeight is > 0 ? $"{PixelWidth} × {PixelHeight}" : null;

    /// <summary>Ignores case and accents. Covers the words inside screenshots as well as the clip's own text.</summary>
    public bool Matches(string query) =>
        TextSearch.Contains(Text, query)
        || TextSearch.Contains(OcrText, query)
        || TextSearch.Contains(SourceAppName, query)
        || TextSearch.Contains(Category, query);
}

/// <summary>The app a clip came from.</summary>
public sealed record SourceApp(string? Name, string? Path)
{
    /// <summary>Files and text dropped onto the panel.</summary>
    public static readonly SourceApp Drop = new("Drop", null);

    public static readonly SourceApp Screenshot = new("Screenshot", null);
}

public static class TextSearch
{
    public static bool Contains(string? field, string query) =>
        field is { Length: > 0 }
        && CultureInfo.CurrentCulture.CompareInfo.IndexOf(
            field, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}

/// <summary>"3.5 MB", the way File Explorer counts it.</summary>
public static class ByteLabel
{
    private static readonly string[] Units = ["bytes", "KB", "MB", "GB", "TB"];

    public static string Format(long bytes)
    {
        if (bytes < 1024) return bytes == 1 ? "1 byte" : $"{bytes} bytes";
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value >= 100 || unit == 1
            ? string.Create(CultureInfo.CurrentCulture, $"{value:0} {Units[unit]}")
            : string.Create(CultureInfo.CurrentCulture, $"{value:0.#} {Units[unit]}");
    }
}

/// <summary>"Just now", "23 min ago", "Yesterday", "3 Sep" — how long ago, the way a person would say it.</summary>
public static class RelativeTime
{
    public static string Format(DateTimeOffset date, DateTimeOffset now)
    {
        var seconds = Math.Max(0, (now - date).TotalSeconds);
        if (seconds < 45) return "Just now";
        if (seconds < 3_600) return $"{Math.Max(1, (int)Math.Round(seconds / 60))} min ago";
        if (seconds < 86_400) return $"{(int)(seconds / 3_600)} hr ago";

        var days = (now.LocalDateTime.Date - date.LocalDateTime.Date).Days;
        if (days <= 1) return "Yesterday";
        if (days < 7) return $"{days} days ago";
        return date.LocalDateTime.ToString("d MMM", CultureInfo.CurrentCulture);
    }
}
