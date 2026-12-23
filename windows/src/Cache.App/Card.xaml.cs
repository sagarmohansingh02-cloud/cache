using Cache.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Cache.App;

/// <summary>
/// One card in the strip: something you copied, or something you downloaded.
/// Click it, drag it out, right-click it for everything else.
///
/// The content is the card — a screenshot fills it, a colour floods it, text
/// sits on it at reading size — so it is recognised before a word is read.
/// Cards are reused as the strip scrolls, so <see cref="Render"/> sets every
/// part, every time.
/// </summary>
public sealed partial class Card : UserControl
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(object), typeof(Card), new PropertyMetadata(null, (card, _) => ((Card)card).ItemChanged()));

    /// <summary>A <see cref="Clip"/> or a <see cref="DownloadRecord"/>.</summary>
    public object? Item
    {
        get => GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    internal const double CardWidth = 152, CardHeight = 114;

    private bool _isHovered;

    public Card()
    {
        InitializeComponent();
        FontFamily = Paint.TextFont;
        DeleteButton.Content = Glyphs.Block(Glyphs.Trash, 11);
        DeleteButton.Background = Paint.Shade;
        LookButton.Background = StarButton.Background = Paint.Shade;
        CopiedGlyph.Text = Glyphs.Check;
    }

    private static PanelWindow Panel => PanelWindow.Shared!;

    private void ItemChanged()
    {
        _isHovered = false;
        Render();
    }

    // MARK: - Drawing

    public void Render()
    {
        Picture.Source = null;
        Picture.Visibility = BigIcon.Visibility = SmallGlyph.Visibility = Body.Visibility = Lines.Visibility = Detail.Visibility = Visibility.Collapsed;
        BigIcon.Source = null;
        Scrim.Background = Paint.CardScrim;
        Face.Background = Paint.CardSurface;
        Heading.Foreground = When.Foreground = Size.Foreground = AppGlyph.Foreground = Paint.Label;
        Heading.FontSize = 12.5;
        Heading.MaxLines = 2;
        Detail.MaxLines = 1;

        switch (Item)
        {
            case Clip clip: RenderClip(clip); break;
            case DownloadRecord record: RenderDownload(record); break;
            default: return;
        }
        RenderState();
    }

    private void RenderClip(Clip clip)
    {
        When.Text = RelativeTime.Format(clip.CreatedAt, Panel.OpenedAt);
        Size.Text = clip.SizeLabel ?? string.Empty;
        ShowAppIcon(clip);

        switch (clip.Kind)
        {
            case ClipKind.Image:
                ShowPicture(clip, FileStorage.PathOf(clip.ThumbnailFilename), null);
                break;
            case ClipKind.Color:
                var color = ClipColor.Parse(clip.Text) ?? new ClipColor(0, 0, 0);
                Face.Background = Paint.Of(color);
                Scrim.Background = color.IsLight ? Paint.LightSwatchScrim : Paint.DarkSwatchScrim;
                var ink = color.IsLight ? Paint.Ink : Paint.Label;
                Heading.Foreground = When.Foreground = Size.Foreground = AppGlyph.Foreground = ink;
                ShowLines(clip.PreviewText.Contains('(') ? clip.PreviewText : clip.PreviewText.ToUpperInvariant(), null, 14);
                break;
            case ClipKind.Link:
                var link = clip.Link;
                var host = link?.Host ?? clip.PreviewText;
                ShowGlyph(Glyphs.Link);
                ShowLines(host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host, link is null || link.PathAndQuery == "/" ? null : Uri.UnescapeDataString(link.PathAndQuery), 13.5);
                Heading.MaxLines = 1;
                Detail.MaxLines = 2;
                break;
            case ClipKind.File:
                var paths = clip.FilePaths;
                var name = paths.Count == 0 ? "File" : Path.GetFileName(paths[0].TrimEnd('\\'));
                if (clip.CardImageFilePath is { } image) ShowPicture(clip, image, name, isShell: true);
                else
                {
                    if (paths.Count > 0) ShowBigIcon(paths[0]);
                    ShowLines(name.Length == 0 ? paths[0] : name, paths.Count > 1 ? $"and {paths.Count - 1} more" : null);
                }
                break;
            case ClipKind.Code:
                Face.Background = Paint.CodeSurface;
                ShowBody(clip.PreviewText, isCode: true);
                break;
            default:
                ShowBody(clip.PreviewText, isCode: false);
                break;
        }
    }

    private void RenderDownload(DownloadRecord record)
    {
        When.Text = RelativeTime.Format(record.AddedAt, Panel.OpenedAt);
        Size.Text = record.SizeLabel ?? string.Empty;
        AppIcon.Visibility = AppGlyph.Visibility = Visibility.Collapsed;

        var where = record.Site is { } site ? $"{record.FolderName} · {site}" : record.FolderName;
        var expectsPicture = record.Kind is DownloadKind.Image or DownloadKind.Video or DownloadKind.Document;
        var key = Pictures.ThumbnailKey(record.Path);
        // The words first: the picture is darkened according to what sits on it.
        ShowLines(record.Name, where);
        if (expectsPicture && Pictures.TryGet(key, out var known) && known is not null) SetPicture(known);
        else
        {
            ShowBigIcon(record.Path);
            if (expectsPicture) _ = LoadThumbnailAsync(record);
        }
        if (Picture.Visibility == Visibility.Visible) Heading.MaxLines = 1;
    }

    private void ShowBody(string text, bool isCode)
    {
        Body.Visibility = Visibility.Visible;
        Body.Text = text;
        Body.FontFamily = isCode ? Paint.CodeFont : Paint.TextFont;
        Body.FontSize = isCode ? 10.5 : 12.5;
        Body.LineHeight = isCode ? 14 : 17;
        Body.MaxLines = isCode ? 5 : 4;
        // Code reads from the top; words sit just above the footer.
        Body.VerticalAlignment = isCode ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Body.TextWrapping = isCode ? TextWrapping.NoWrap : TextWrapping.Wrap;
    }

    private void ShowLines(string heading, string? detail, double size = 12.5)
    {
        Lines.Visibility = Visibility.Visible;
        Heading.Text = heading;
        Heading.FontSize = size;
        Detail.Text = detail ?? string.Empty;
        Detail.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowGlyph(string glyph)
    {
        SmallGlyph.Text = glyph;
        SmallGlyph.Visibility = Visibility.Visible;
    }

    private void ShowBigIcon(string path)
    {
        BigIcon.Visibility = Visibility.Visible;
        if (Pictures.TryGet(Pictures.IconKey(path, 96), out var known)) BigIcon.Source = known;
        else _ = LoadAsync(BigIcon, Item, () => Pictures.IconAsync(path, 96));
    }

    private void ShowPicture(Clip clip, string? path, string? caption, bool isShell = false)
    {
        if (caption is not null)
        {
            ShowLines(caption, null);
            Heading.MaxLines = 1;
        }
        if (path is null) return;
        if (Pictures.TryGet(isShell ? Pictures.ThumbnailKey(path) : path, out var known) && known is not null)
        {
            SetPicture(known);
            return;
        }
        ShowGlyph(clip.IsScreenshot ? Glyphs.Screenshot : Glyphs.Picture);
        _ = LoadPictureAsync(isShell ? () => Pictures.ThumbnailAsync(path) : () => Pictures.FileAsync(path));
    }

    private async Task LoadPictureAsync(Func<Task<ImageSource?>> load)
    {
        var item = Item;
        var picture = await load();
        // The card may be showing something else by now.
        if (picture is null || !ReferenceEquals(item, Item)) return;
        SmallGlyph.Visibility = Visibility.Collapsed;
        SetPicture(picture);
    }

    private async Task LoadThumbnailAsync(DownloadRecord record)
    {
        var picture = await Pictures.ThumbnailAsync(record.Path);
        if (picture is null || !ReferenceEquals(record, Item)) return;
        BigIcon.Visibility = Visibility.Collapsed;
        Heading.MaxLines = 1;
        SetPicture(picture);
    }

    private async Task LoadAsync(Image target, object? item, Func<Task<ImageSource?>> load)
    {
        var picture = await load();
        if (ReferenceEquals(item, Item)) target.Source = picture;
    }

    private void SetPicture(ImageSource picture)
    {
        var (width, height) = picture switch
        {
            BitmapImage image => (image.PixelWidth, image.PixelHeight),
            WriteableBitmap image => (image.PixelWidth, image.PixelHeight),
            _ => (4, 3),
        };
        var aspect = width / (double)Math.Max(1, height);
        // A panorama or a thin strip, cropped to fill, would be a meaningless
        // close-up. Show the whole of it instead, clear of the footer.
        var isLetterboxed = aspect is > CardWidth / CardHeight * 1.75 or < CardWidth / CardHeight / 2.2;
        Picture.Stretch = isLetterboxed ? Stretch.Uniform : Stretch.UniformToFill;
        Picture.Margin = isLetterboxed ? new Thickness(10, 10, 10, Lines.Visibility == Visibility.Visible ? 44 : 29) : default;
        Picture.Source = picture;
        Picture.Visibility = Visibility.Visible;
        Scrim.Background = isLetterboxed ? Paint.CardScrim : Lines.Visibility == Visibility.Visible ? Paint.NamedPictureScrim : Paint.PictureScrim;
    }

    private void ShowAppIcon(Clip clip)
    {
        AppIcon.Source = null;
        AppGlyph.Text = clip.IsScreenshot ? Glyphs.Screenshot : clip.SourceAppName == SourceApp.Drop.Name ? Glyphs.Drop : string.Empty;
        AppGlyph.Visibility = AppGlyph.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AppIcon.Visibility = Visibility.Collapsed;
        if (AppGlyph.Text.Length > 0 || clip.SourceAppPath is not { } path) return;
        AppIcon.Visibility = Visibility.Visible;
        if (Pictures.TryGet(Pictures.IconKey(path, 48), out var known)) AppIcon.Source = known;
        else _ = LoadAsync(AppIcon, clip, () => Pictures.IconAsync(path, 48));
    }

    /// <summary>The parts that depend on the pointer, the keyboard and the panel rather than on the content.</summary>
    public void RenderState()
    {
        Footer.ColumnSpacing = AppIcon.Visibility == Visibility.Visible || AppGlyph.Visibility == Visibility.Visible ? 5 : 0;
        var isSelected = Panel.IsSelected(Item);
        Outline.BorderBrush = isSelected ? Paint.Label : _isHovered ? Paint.HairlineHover : Paint.Hairline;
        Outline.BorderThickness = new Thickness(isSelected ? 2 : 1);
        Copied.Visibility = Panel.IsCopied(Item) ? Visibility.Visible : Visibility.Collapsed;

        var number = Panel.ShortcutNumber(Item);
        Badge.Visibility = number is null ? Visibility.Collapsed : Visibility.Visible;
        BadgeText.Text = number is null ? string.Empty : $"Ctrl {number}";
        DeleteButton.Visibility = _isHovered && number is null ? Visibility.Visible : Visibility.Collapsed;
        LookButton.Visibility = _isHovered ? Visibility.Visible : Visibility.Collapsed;

        if (Item is Clip clip)
        {
            LookButton.Content = Glyphs.Block(Glyphs.Eye, 11);
            Describe(LookButton, "Preview");
            StarButton.Visibility = _isHovered || clip.IsPinned ? Visibility.Visible : Visibility.Collapsed;
            StarButton.Content = Glyphs.Block(clip.IsPinned ? Glyphs.StarFilled : Glyphs.Star, 11);
            Describe(StarButton, clip.IsPinned ? "Unstar" : "Star");
        }
        else
        {
            LookButton.Content = Glyphs.Block(Glyphs.Folder, 11);
            Describe(LookButton, "Show in folder");
            StarButton.Visibility = Visibility.Collapsed;
        }
    }

    private static void Describe(Button button, string text)
    {
        if (AutomationProperties.GetName(button) == text) return;
        AutomationProperties.SetName(button, text);
        ToolTipService.SetToolTip(button, text);
    }

    // MARK: - Pointer

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = true;
        RenderState();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        RenderState();
    }

    private void OnDeleteEntered(object sender, PointerRoutedEventArgs e) => DeleteButton.Background = Paint.Destructive;
    private void OnDeleteExited(object sender, PointerRoutedEventArgs e) => DeleteButton.Background = Paint.Shade;

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        // A press on a corner button is not a press on the card.
        for (var at = e.OriginalSource as DependencyObject; at is not null && at != this; at = VisualTreeHelper.GetParent(at))
        {
            if (at is Button) return;
        }
        e.Handled = true;
        if (Item is { } item) Panel.Choose(item);
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (Item is { } item) Panel.ShowMenu(item, this, e.GetPosition(this));
    }

    private void OnDelete(object sender, RoutedEventArgs e) { if (Item is { } item) Panel.Delete(item); }
    private void OnLook(object sender, RoutedEventArgs e) { if (Item is { } item) Panel.Look(item); }
    private void OnStar(object sender, RoutedEventArgs e) { if (Item is Clip clip) Panel.ToggleStar(clip); }

    private async void OnDragStarting(UIElement sender, DragStartingEventArgs e)
    {
        if (Item is not { } item) { e.Cancel = true; return; }
        var deferral = e.GetDeferral();
        try { if (!await Panel.FillDragAsync(item, e)) e.Cancel = true; }
        finally { deferral.Complete(); }
    }

    private void OnDropCompleted(UIElement sender, DropCompletedEventArgs e) => Panel.DragEnded();

    // MARK: - Screen readers

    protected override AutomationPeer OnCreateAutomationPeer() => new CardPeer(this);

    private string Description
    {
        get
        {
            var parts = new List<string>();
            if (Item is Clip clip)
            {
                parts.Add(clip.IsScreenshot ? "Screenshot" : clip.Kind.SingularName());
                if (clip.Kind != ClipKind.Image) parts.Add(clip.PreviewText.Length > 80 ? clip.PreviewText[..80] : clip.PreviewText);
                else if (!string.IsNullOrEmpty(clip.OcrText)) parts.Add(clip.OcrText.Length > 80 ? clip.OcrText[..80] : clip.OcrText);
                if (clip.SourceAppName is { } app && !clip.IsScreenshot) parts.Add($"from {app}");
                parts.Add(When.Text);
                if (clip.IsPinned) parts.Add("starred");
            }
            else if (Item is DownloadRecord record)
            {
                parts.AddRange(new[] { "Download", record.Name, $"in {record.FolderName}", When.Text });
            }
            return string.Join(", ", parts);
        }
    }

    private sealed partial class CardPeer(Card card) : FrameworkElementAutomationPeer(card), IInvokeProvider
    {
        protected override string GetNameCore() => ((Card)Owner).Description;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override string GetClassNameCore() => nameof(Card);
        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);

        public void Invoke()
        {
            if (((Card)Owner).Item is { } item) Panel.Choose(item);
        }
    }
}
