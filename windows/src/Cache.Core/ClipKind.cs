using System.Text.RegularExpressions;

namespace Cache.Core;

/// <summary>What a clip is. The storage values match the macOS app's.</summary>
public enum ClipKind
{
    Text,
    Link,
    Code,
    Color,
    File,
    Image,
}

public static class ClipKindExtensions
{
    public static string ToStorageValue(this ClipKind kind) => kind switch
    {
        ClipKind.File => "file",
        ClipKind.Image => "image",
        ClipKind.Color => "color",
        ClipKind.Code => "code",
        ClipKind.Link => "link",
        _ => "text",
    };

    public static ClipKind FromStorageValue(string? value) => value switch
    {
        "file" => ClipKind.File,
        "image" => ClipKind.Image,
        "color" => ClipKind.Color,
        "code" => ClipKind.Code,
        "link" => ClipKind.Link,
        _ => ClipKind.Text,
    };

    /// <summary>Chip label.</summary>
    public static string PluralName(this ClipKind kind) => kind switch
    {
        ClipKind.File => "Files",
        ClipKind.Image => "Images",
        ClipKind.Color => "Colors",
        ClipKind.Code => "Code",
        ClipKind.Link => "Links",
        _ => "Text",
    };

    public static string SingularName(this ClipKind kind) => kind switch
    {
        ClipKind.File => "File",
        ClipKind.Image => "Image",
        ClipKind.Color => "Color",
        ClipKind.Code => "Code",
        ClipKind.Link => "Link",
        _ => "Text",
    };
}

/// <summary>
/// The string half of type detection, rule for rule the macOS app's. Files and
/// images are decided by which clipboard formats are present, not here.
/// </summary>
public static partial class ClipKindDetector
{
    /// <summary>
    /// Most specific first: a colour is also valid text, and so is a link.
    /// </summary>
    public static ClipKind Detect(string text)
    {
        // Colours and links are short. Skipping the patterns on a huge paste
        // keeps a copy of a whole log file instant.
        if (text.Length <= 8_192)
        {
            var trimmed = text.Trim();
            if (IsColor(trimmed)) return ClipKind.Color;
            if (IsLink(trimmed)) return ClipKind.Link;
        }
        return IsCode(text) ? ClipKind.Code : ClipKind.Text;
    }

    /// <summary>
    /// <c>#RGB</c>, <c>#RGBA</c>, <c>#RRGGBB</c>, <c>#RRGGBBAA</c>, a bare
    /// <c>RRGGBB</c> that mixes letters and digits, or CSS <c>rgb()</c> /
    /// <c>hsl()</c>.
    ///
    /// A bare six-digit number is deliberately not a colour: that is what a
    /// one-time passcode looks like.
    /// </summary>
    private static bool IsColor(string value) =>
        HashedHex().IsMatch(value) || BareHex().IsMatch(value) || Functional().IsMatch(value);

    /// <summary>Parses as an address and is a web one. The scheme check stops ordinary words being treated as links.</summary>
    private static bool IsLink(string value)
    {
        if (value.Length == 0 || value.Any(char.IsWhiteSpace)) return false;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0;
    }

    /// <summary>Conservative: a semicolon alone is a sentence, so code also has to span lines.</summary>
    private static bool IsCode(string value)
    {
        if (!value.Contains('\n')) return false;
        string[] markers = ["{", "}", ";", "=>", "def ", "func ", "import ", "const ", "return ", "</"];
        return markers.Any(value.Contains);
    }

    [GeneratedRegex("^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{4}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex HashedHex();

    [GeneratedRegex("^(?=[0-9A-Fa-f]*[A-Fa-f])(?=[0-9A-Fa-f]*[0-9])[0-9A-Fa-f]{6}$")]
    private static partial Regex BareHex();

    [GeneratedRegex(@"^(rgba?|hsla?)\([^)]*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex Functional();
}
