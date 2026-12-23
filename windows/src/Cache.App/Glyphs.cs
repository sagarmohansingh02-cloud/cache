using Cache.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cache.App;

/// <summary>Windows' own icon font, by name.</summary>
internal static class Glyphs
{
    public const string Search = "\uE721", Star = "\uE734", StarFilled = "\uE735", Pause = "\uE769", Play = "\uE768", Settings = "\uE713";
    public const string Trash = "\uE74D", Eye = "\uE890", Folder = "\uE8B7", Link = "\uE71B", Copy = "\uE8C8", Check = "\uE73E", Close = "\uE711";
    public const string Download = "\uE896", Clipboard = "\uE77F", Picture = "\uE8B9", Screenshot = "\uE722", Add = "\uE710";
    public const string Text = "\uE8E9", Code = "\uE943", Color = "\uE790", File = "\uE8A5", Drop = "\uE896", Warning = "\uE7BA", Lock = "\uE72E";

    public static string For(ClipKind kind) => kind switch
    {
        ClipKind.Link => Link,
        ClipKind.Code => Code,
        ClipKind.Color => Color,
        ClipKind.File => File,
        ClipKind.Image => Picture,
        _ => Text,
    };

    public static TextBlock Block(string glyph, double size, Brush? brush = null) => new()
    {
        Text = glyph,
        FontSize = size,
        Style = (Style)Application.Current.Resources["Glyph"],
        Foreground = brush ?? Paint.Label,
    };
}

/// <summary>The theme's brushes, for the parts of the panel that are built in code.</summary>
internal static class Paint
{
    private static Brush Get(string key) => (Brush)Application.Current.Resources[key];

    public static Brush Ink { get; } = Get("Ink");
    public static Brush Raised { get; } = Get("Raised");
    public static Brush Control { get; } = Get("Control");
    public static Brush Label { get; } = Get("Label");
    public static Brush SecondaryLabel { get; } = Get("SecondaryLabel");
    public static Brush TertiaryLabel { get; } = Get("TertiaryLabel");
    public static Brush Hairline { get; } = Get("Hairline");
    public static Brush HairlineHover { get; } = Get("HairlineHover");
    public static Brush Destructive { get; } = Get("Destructive");
    public static Brush CardSurface { get; } = Get("CardSurface");
    public static Brush CodeSurface { get; } = Get("CodeSurface");
    public static Brush CardScrim { get; } = Get("CardScrim");
    public static Brush PictureScrim { get; } = Get("PictureScrim");
    public static Brush NamedPictureScrim { get; } = Get("NamedPictureScrim");
    public static Brush DarkSwatchScrim { get; } = Get("DarkSwatchScrim");
    public static Brush LightSwatchScrim { get; } = Get("LightSwatchScrim");
    /// <summary>Behind a corner button, so it reads over any picture.</summary>
    public static Brush Shade { get; } = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA0, 0, 0, 0));
    public static Brush InkFaint { get; } = new SolidColorBrush(Windows.UI.Color.FromArgb(0x78, 0, 0, 0));

    public static FontFamily TextFont { get; } = (FontFamily)Application.Current.Resources["TextFont"];
    public static FontFamily CodeFont { get; } = (FontFamily)Application.Current.Resources["CodeFont"];

    public static SolidColorBrush Of(ClipColor color) => new(Windows.UI.Color.FromArgb(color.A8, color.R8, color.G8, color.B8));
}
