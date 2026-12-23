using Cache.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cache.App;

/// <summary>
/// A closer look at one clip, hanging below the panel. For a screenshot, the
/// text that was read sits beside the picture it came from, ready to select.
/// </summary>
public sealed partial class PanelWindow
{
    private const double PreviewGap = 8;

    private bool HasPreview => PreviewHost.Visibility == Visibility.Visible;

    private static (double Width, double Height) PreviewSize(Clip clip) => clip.Kind switch
    {
        ClipKind.Image => (640, 320),
        ClipKind.Color => (460, 240),
        ClipKind.File or ClipKind.Link => (520, 190),
        _ => (560, 280),
    };

    internal void ShowPreview(Clip clip)
    {
        if (!IsOpen) return;
        var (width, height) = PreviewSize(clip);
        width = Math.Min(width, _width);
        // A small screen gets a shorter preview, so the two together never take it over.
        height = Math.Min(height, Math.Max(190, ((_screen.Bottom - _screen.Top) / _scale * 0.62) - PanelHeight - PreviewGap));

        PreviewHost.Content = new Border
        {
            Width = width,
            Height = height,
            Background = Paint.Ink,
            BorderBrush = Paint.Hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Child = Rows(PreviewHeader(clip), PreviewBody(clip)),
        };
        PreviewHost.Visibility = Visibility.Visible;
        Place(_width, PanelHeight + PreviewGap + height);
    }

    private void HidePreview()
    {
        if (!HasPreview) return;
        PreviewHost.Visibility = Visibility.Collapsed;
        PreviewHost.Content = null;
        Place(_width, PanelHeight);
        // The preview was under the pointer. Without it the pointer is
        // outside, which must not close the panel on the next nudge.
        _pointerHasBeenInside = PointerIsInside();
    }

    private static Grid Rows(UIElement header, UIElement body)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(50) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        grid.RowDefinitions.Add(new RowDefinition());
        var line = new Border { Background = Paint.Hairline };
        Grid.SetRow(line, 1);
        Grid.SetRow((FrameworkElement)body, 2);
        grid.Children.Add(header);
        grid.Children.Add(line);
        grid.Children.Add(body);
        return grid;
    }

    private Grid PreviewHeader(Clip clip)
    {
        var header = new Grid { Padding = new Thickness(12, 0, 11, 0), ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Background = Paint.Raised, VerticalAlignment = VerticalAlignment.Center,
            Child = Glyphs.Block(clip.IsScreenshot ? Glyphs.Screenshot : Glyphs.For(clip.Kind), 12),
        });

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        titles.Children.Add(new TextBlock { Text = clip.IsScreenshot ? "Screenshot" : clip.Kind.SingularName(), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Paint.Label });
        titles.Children.Add(new TextBlock { Text = Facts(clip), FontSize = 11, Foreground = Paint.SecondaryLabel, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var delete = RoundPreviewButton(Glyphs.Trash, "Delete", () => Delete(clip));
        delete.PointerEntered += (_, _) => delete.Background = Paint.Destructive;
        delete.PointerExited += (_, _) => delete.Background = Paint.Raised;
        // Kept apart from Copy and Close, so neither click lands on it.
        delete.Margin = new Thickness(0, 0, 6, 0);
        buttons.Children.Add(delete);
        if (!string.IsNullOrEmpty(clip.OcrText)) buttons.Children.Add(PillButton("Copy text", false, () => CopyText(clip.OcrText)));
        if (clip.Link is { } link) buttons.Children.Add(PillButton("Open", false, () => OpenLink(link)));
        if (FolderPath(clip) is { } path) buttons.Children.Add(PillButton("Show in folder", false, () => ShowInFolder(path)));
        buttons.Children.Add(PillButton("Copy", true, () => Choose(clip)));
        buttons.Children.Add(RoundPreviewButton(Glyphs.Close, "Close (Esc)", HidePreview));
        Grid.SetColumn(buttons, 2);
        header.Children.Add(buttons);
        return header;
    }

    /// <summary>"1512 × 982 · 3.5 MB · Chrome · 5 min ago"</summary>
    private string Facts(Clip clip)
    {
        var facts = new List<string>();
        if (clip.DimensionsLabel is { } dimensions) facts.Add(dimensions);
        if (clip.SizeLabel is { } size) facts.Add(size);
        if (clip.Kind is ClipKind.Text or ClipKind.Code) facts.Add($"{_services.Store.FullText(clip).Length:N0} characters");
        if (clip.SourceAppName is { } app && !clip.IsScreenshot) facts.Add(app);
        facts.Add(RelativeTime.Format(clip.CreatedAt, DateTimeOffset.Now));
        return string.Join(" · ", facts);
    }

    private UIElement PreviewBody(Clip clip) => clip.Kind switch
    {
        ClipKind.Image => PictureBody(clip),
        ClipKind.Color => ColorBody(clip),
        ClipKind.File => FilesBody(clip),
        _ => Scrolling(Selectable(PreviewableText(clip), clip.Kind == ClipKind.Code ? 11.5 : 13, clip.Kind == ClipKind.Code)),
    };

    /// <summary>Laying out a whole novel would freeze the panel. Copying still copies all of it.</summary>
    private string PreviewableText(Clip clip)
    {
        const int Limit = 60_000;
        var text = _services.Store.FullText(clip);
        return text.Length > Limit ? text[..Limit] + "\n\n… and more. Copy it to get everything." : text;
    }

    private static TextBlock Selectable(string text, double size, bool isCode = false) => new()
    {
        Text = text,
        FontSize = size,
        FontFamily = isCode ? Paint.CodeFont : Paint.TextFont,
        LineHeight = Math.Round(size * 1.5),
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        Foreground = Paint.Label,
    };

    private static ScrollViewer Scrolling(UIElement content) => new() { Content = content, Padding = new Thickness(16, 14, 16, 14) };

    private static Grid PictureBody(Clip clip)
    {
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });

        var picture = new Image { Stretch = Stretch.Uniform, MaxWidth = clip.PixelWidth ?? 4_000, MaxHeight = clip.PixelHeight ?? 4_000 };
        body.Children.Add(new Border { Margin = new Thickness(14), Child = picture });
        // Never drawn larger than it is. The thumbnail at once, then the real one over it.
        if (FileStorage.PathOf(clip.ThumbnailFilename) is { } small && Pictures.TryGet(small, out var known)) picture.Source = known;
        if (FileStorage.PathOf(clip.ImageFilename) is { } path) _ = LoadAsync();
        async Task LoadAsync()
        {
            if (await LargePictureAsync(path) is { } large) picture.Source = large;
        }

        var line = new Border { Background = Paint.Hairline };
        Grid.SetColumn(line, 1);
        body.Children.Add(line);

        var words = new StackPanel { Spacing = 8 };
        words.Children.Add(new TextBlock { Text = "Text in image", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Paint.TertiaryLabel });
        words.Children.Add(string.IsNullOrEmpty(clip.OcrText)
            ? new TextBlock { Text = clip.OcrText is null ? "Reading the text in this image…" : "No text found in this image.", FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Paint.SecondaryLabel }
            : Selectable(clip.OcrText, 12));
        var column = Scrolling(words);
        Grid.SetColumn(column, 2);
        body.Children.Add(column);
        return body;
    }

    private static async Task<ImageSource?> LargePictureAsync(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Decoded near the size it is shown at: a 4K screenshot at full size would be 33 MB in memory.
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Logical, DecodePixelHeight = 640 };
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            return bitmap;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }

    private Grid ColorBody(Clip clip)
    {
        var color = ClipColor.Parse(clip.Text) ?? new ClipColor(0, 0, 0);
        var body = new Grid { Padding = new Thickness(14), ColumnSpacing = 14 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(new Border { Background = Paint.Of(color), CornerRadius = new CornerRadius(14), BorderBrush = Paint.Hairline, BorderThickness = new Thickness(1) });

        var rows = new StackPanel { Spacing = 5 };
        foreach (var notation in color.Notations())
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = notation.Label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Paint.TertiaryLabel, VerticalAlignment = VerticalAlignment.Center });
            var value = new TextBlock { Text = notation.Value, FontSize = 12, FontFamily = Paint.CodeFont, Foreground = Paint.Label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            var button = PillButton(string.Empty, false, () => CopyText(notation.Value));
            button.Content = row;
            button.Height = 30;
            button.CornerRadius = new CornerRadius(8);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(button, $"Copy {notation.Label}, {notation.Value}");
            rows.Children.Add(button);
        }
        rows.Children.Add(new TextBlock { Text = "Click a value to copy it.", FontSize = 11, Foreground = Paint.TertiaryLabel, Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumn(rows, 1);
        body.Children.Add(rows);
        return body;
    }

    private static ScrollViewer FilesBody(Clip clip)
    {
        var rows = new StackPanel { Spacing = 12 };
        foreach (var path in clip.FilePaths.Take(200))
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = new Image { Width = 32, Height = 32 };
            _ = LoadIconAsync();
            async Task LoadIconAsync() => icon.Source = await Pictures.IconAsync(path, 96);
            row.Children.Add(icon);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = Path.GetFileName(path.TrimEnd('\\')), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Paint.Label, TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(new TextBlock { Text = Path.GetDirectoryName(path), FontSize = 12, Foreground = Paint.SecondaryLabel, IsTextSelectionEnabled = true, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            rows.Children.Add(row);
        }
        return Scrolling(rows);
    }

    private static Button PillButton(string title, bool isPrimary, Action run)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["PanelButton"],
            Background = isPrimary ? Paint.Label : Paint.Raised,
            Foreground = isPrimary ? Paint.Ink : Paint.Label,
            Content = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Height = 26,
            Padding = new Thickness(11, 0, 11, 0),
            CornerRadius = new CornerRadius(13),
        };
        button.Click += (_, _) => run();
        return button;
    }

    private static Button RoundPreviewButton(string glyph, string help, Action run)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["PanelButton"],
            Background = Paint.Raised,
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Content = Glyphs.Block(glyph, 11),
        };
        AutomationProperties.SetName(button, help);
        ToolTipService.SetToolTip(button, help);
        button.Click += (_, _) => run();
        return button;
    }
}
