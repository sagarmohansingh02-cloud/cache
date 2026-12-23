using System.Collections.ObjectModel;
using System.Diagnostics;
using Cache.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cache.App;

/// <summary>What is on the panel: the two shelves, their chips and cards, and what the buttons do.</summary>
public sealed partial class PanelWindow
{
    private enum Shelf { Clipboard, Downloads }

    private Shelf _shelf = Shelf.Clipboard;
    private ClipFilter _filter = ClipFilter.Everything;
    private DownloadKind? _downloadFilter;
    private bool _starredOnly, _showsHints, _isNaming;
    private Clip? _waitingForCollection;
    private object? _selected, _copied;
    private int _unseenDownloads;

    /// <summary>What the strip is showing, in order.</summary>
    private readonly ObservableCollection<object> _shown = [];
    private Dictionary<object, int> _numbers = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Taken off, but not yet for good: each waits five seconds in case of an
    /// Undo. The way back is on screen, which is why nothing asks "Are you sure?".
    /// </summary>
    private readonly List<object> _removed = [];

    private bool OnDownloads => _shelf == Shelf.Downloads && _services.Settings.Current.ShowsDownloads;

    private void SetUpContents()
    {
        SearchGlyph.Text = Glyphs.Search;
        EmptyGlyph.Text = Glyphs.Clipboard;
        SettingsButton.Content = Glyphs.Block(Glyphs.Settings, 13);
        Cards.ItemsSource = _shown;
        Root.FontFamilyFor(Paint.TextFont);

        _services.Store.Changed += RefreshIfOpen;
        _services.Downloads.Changed += RefreshIfOpen;
        _services.Settings.Changed += _ => RefreshIfOpen();
    }

    private void RefreshIfOpen()
    {
        if (IsOpen) Refresh();
    }

    // MARK: - Coming and going

    private void PrepareToOpen()
    {
        if (!_services.Settings.Current.ShowsDownloads) _shelf = Shelf.Clipboard;
        if (OnDownloads) _unseenDownloads = 0;
        _selected = _copied = null;
        Strip.ChangeView(0, null, null, disableAnimation: true);
        ChipScroller.ChangeView(0, null, null, disableAnimation: true);
        Refresh();
    }

    /// <summary>Back to a clean slate once the panel is out of sight.</summary>
    private void FinishClosing()
    {
        Search.Text = string.Empty;
        _selected = _copied = _waitingForCollection = null;
        _isNaming = false;
    }

    private void LetGo()
    {
        _shown.Clear();
        Chips.Children.Clear();
    }

    /// <summary>The next open shows whatever happened last: a copy, or a download.</summary>
    internal void ClipArrived(Clip clip)
    {
        // Copying something that was just deleted brings it back.
        _removed.RemoveAll(r => ReferenceEquals(r, clip));
        if (IsOpen)
        {
            Refresh();
            return;
        }
        // Nor does it open on a filter that would hide what was just copied.
        _shelf = Shelf.Clipboard;
        _filter = ClipFilter.Everything;
        _starredOnly = false;
    }

    internal void DownloadArrived()
    {
        if (!IsOpen)
        {
            _shelf = Shelf.Downloads;
            _downloadFilter = null;
        }
        else if (!OnDownloads)
        {
            _unseenDownloads++;
            Refresh();
        }
    }

    // MARK: - Drawing

    private void Refresh()
    {
        RenderTopRow();
        var hidden = _removed.ToHashSet(ReferenceEqualityComparer.Instance);
        List<object> wanted;
        if (OnDownloads)
        {
            var live = _services.Downloads.Records.Where(r => !hidden.Contains(r)).ToList();
            var query = Search.Text.Trim();
            wanted = [.. live.Where(r => (_downloadFilter is null || r.Kind == _downloadFilter) && (query.Length == 0 || r.Matches(query)))];
            RenderDownloadChips(live);
        }
        else
        {
            var index = new ClipIndex(_services.Store.Clips.Where(c => !hidden.Contains(c)), _filter, _starredOnly, Search.Text);
            wanted = [.. index.Visible];
            RenderClipChips(index);
        }

        if (_selected is not null && !wanted.Contains(_selected)) _selected = null;
        _numbers = new(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < Math.Min(9, wanted.Count); i++) _numbers[wanted[i]] = i + 1;
        Show(wanted);

        Empty.Visibility = wanted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (wanted.Count == 0) EmptyText.Text = EmptyMessage();
    }

    /// <summary>Changes only the cards that changed, so the ones that stay don't flicker or lose their place.</summary>
    private void Show(List<object> wanted)
    {
        var keep = wanted.ToHashSet(ReferenceEqualityComparer.Instance);
        var leaving = _shown.Count(item => !keep.Contains(item));
        if (_shown.Count == 0 || leaving > 24 || Math.Abs(wanted.Count - (_shown.Count - leaving)) > 24)
        {
            _shown.Clear();
            foreach (var item in wanted) _shown.Add(item);
            return;
        }
        for (var i = _shown.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(_shown[i])) _shown.RemoveAt(i);
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < _shown.Count && ReferenceEquals(_shown[i], wanted[i])) continue;
            var from = -1;
            for (var j = i + 1; j < _shown.Count && from < 0; j++) if (ReferenceEquals(_shown[j], wanted[i])) from = j;
            if (from >= 0) _shown.Move(from, i);
            else _shown.Insert(i, wanted[i]);
        }
        foreach (var card in CardsOnScreen()) card.Render();
    }

    private IEnumerable<Card> CardsOnScreen()
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(Cards); i++)
        {
            if (VisualTreeHelper.GetChild(Cards, i) is Card { Item: not null } card) yield return card;
        }
    }

    private void RenderStates()
    {
        foreach (var card in CardsOnScreen()) card.RenderState();
    }

    private void RenderTopRow()
    {
        var showsDownloads = _services.Settings.Current.ShowsDownloads;
        Tabs.Visibility = showsDownloads ? Visibility.Visible : Visibility.Collapsed;
        RenderTab(ClipboardTab, Glyphs.Clipboard, "Clipboard", !OnDownloads);
        RenderTab(DownloadsTab, Glyphs.Download, "Downloads", OnDownloads);
        UnseenBadge.Visibility = _unseenDownloads > 0 && !OnDownloads ? Visibility.Visible : Visibility.Collapsed;
        UnseenCount.Text = _unseenDownloads > 99 ? "99+" : _unseenDownloads.ToString();

        Search.PlaceholderText = OnDownloads ? "Search downloads" : "Search";
        UndoPill.Visibility = _removed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UndoLabel.Text = _removed.LastOrDefault() is DownloadRecord ? "Removed" : "Deleted";

        StarredButton.Visibility = PauseButton.Visibility = OnDownloads ? Visibility.Collapsed : Visibility.Visible;
        RenderRound(StarredButton, _starredOnly ? Glyphs.StarFilled : Glyphs.Star, _starredOnly, _starredOnly ? "Show everything" : "Show starred only");
        var isPaused = _services.Settings.Current.IsPaused;
        RenderRound(PauseButton, isPaused ? Glyphs.Play : Glyphs.Pause, isPaused, isPaused ? "Capture is paused. Resume" : "Pause capture");
    }

    private static void RenderTab(Button button, string glyph, string title, bool isActive)
    {
        var ink = isActive ? Paint.Ink : Paint.Label;
        button.Background = isActive ? Paint.Label : Paint.Raised;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(Glyphs.Block(glyph, 12, ink));
        if (isActive) row.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
        button.Padding = isActive ? new Thickness(10, 0, 11, 0) : default;
        button.Content = row;
        AutomationProperties.SetName(button, title);
        ToolTipService.SetToolTip(button, isActive ? null : $"Show {title.ToLowerInvariant()} (Tab)");
    }

    private static void RenderRound(Button button, string glyph, bool isActive, string help)
    {
        button.Background = isActive ? Paint.Label : Paint.Control;
        button.Content = Glyphs.Block(glyph, 13, isActive ? Paint.Ink : Paint.Label);
        AutomationProperties.SetName(button, help);
        ToolTipService.SetToolTip(button, help);
    }

    // MARK: - Chips

    private void RenderClipChips(ClipIndex index)
    {
        // While a name is being typed, the row stays as it is.
        if (_isNaming && Chips.Children.OfType<Border>().Any()) return;

        var chips = new List<(string Title, ClipFilter Filter)> { ("History", ClipFilter.Everything) };
        void AddIfUsed(string title, ClipFilter filter)
        {
            if (index.Count(filter) > 0 || _filter == filter) chips.Add((title, filter));
        }
        AddIfUsed("Screenshots", new ClipFilter.Screenshots());
        foreach (var kind in new[] { ClipKind.Image, ClipKind.Link, ClipKind.Color, ClipKind.Text, ClipKind.Code, ClipKind.File })
        {
            AddIfUsed(kind.PluralName(), new ClipFilter.OfKind(kind));
        }
        var collections = _services.Settings.Current.Collections;
        foreach (var name in collections.Concat(index.Collections.Keys.Order().Except(collections))) chips.Add((name, new ClipFilter.InCollection(name)));

        Chips.Children.Clear();
        foreach (var (title, filter) in chips)
        {
            var chip = Chip(title, index.Count(filter), _filter == filter, () => { _filter = filter; ShowFromTheStart(); });
            if (filter is ClipFilter.InCollection collection)
            {
                var menu = new MenuFlyout();
                menu.Items.Add(MenuItem($"Delete collection “{collection.Name}”", () => RemoveCollection(collection.Name)));
                Track(menu);
                chip.ContextFlyout = menu;
            }
            Chips.Children.Add(chip);
        }
        if (_isNaming) Chips.Children.Add(NamingField());
        else
        {
            var add = new Button
            {
                Style = (Style)Application.Current.Resources["PanelButton"],
                Background = Paint.Raised,
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Content = Glyphs.Block(Glyphs.Add, 12),
            };
            AutomationProperties.SetName(add, "New collection");
            ToolTipService.SetToolTip(add, "New collection");
            add.Click += (_, _) => StartNaming(null);
            Chips.Children.Add(add);
        }
    }

    private void RenderDownloadChips(List<DownloadRecord> live)
    {
        Chips.Children.Clear();
        Chips.Children.Add(Chip("All", live.Count, _downloadFilter is null, () => { _downloadFilter = null; ShowFromTheStart(); }));
        foreach (var kind in Enum.GetValues<DownloadKind>())
        {
            var count = live.Count(r => r.Kind == kind);
            if (count > 0 || _downloadFilter == kind) Chips.Children.Add(Chip(kind.PluralName(), count, _downloadFilter == kind, () => { _downloadFilter = kind; ShowFromTheStart(); }));
        }
    }

    private static Button Chip(string title, int count, bool isActive, Action choose)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock { Text = title, FontSize = 12.5, Foreground = isActive ? Paint.Ink : Paint.Label });
        row.Children.Add(new TextBlock { Text = count.ToString(), FontSize = 12.5, Foreground = isActive ? Paint.InkFaint : Paint.TertiaryLabel });
        var chip = new Button
        {
            Style = (Style)Application.Current.Resources["PanelButton"],
            Background = isActive ? Paint.Label : Paint.Raised,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 0, 12, 0),
            Content = row,
        };
        AutomationProperties.SetName(chip, $"{title}, {count}{(isActive ? ", selected" : string.Empty)}");
        chip.Click += (_, _) => choose();
        return chip;
    }

    private void ShowFromTheStart()
    {
        _selected = null;
        HidePreview();
        Strip.ChangeView(0, null, null, disableAnimation: true);
        Refresh();
    }

    // MARK: - Collections

    private void StartNaming(Clip? clip)
    {
        _waitingForCollection = clip;
        _isNaming = true;
        TakeFocusWithoutSearch();
        Refresh();
    }

    private Border NamingField()
    {
        var field = new TextBox { Style = (Style)Application.Current.Resources["BareTextBox"], PlaceholderText = "Collection name", FontSize = 12.5, Width = 130, MaxLength = 40 };
        AutomationProperties.SetName(field, "Collection name");
        field.Loaded += (_, _) => field.Focus(FocusState.Programmatic);
        field.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            FinishNaming(field.Text.Trim());
        };
        return new Border { Height = 28, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), BorderBrush = Paint.HairlineHover, Padding = new Thickness(12, 0, 12, 0), Child = field };
    }

    private void FinishNaming(string name)
    {
        _isNaming = false;
        var clip = _waitingForCollection;
        _waitingForCollection = null;
        if (name.Length > 0)
        {
            if (!_services.Settings.Current.Collections.Contains(name)) _services.Settings.Update(nameof(SettingsData.Collections), s => s.Collections.Add(name));
            if (clip is not null) _services.Store.SetCollection(clip, name);
            _filter = new ClipFilter.InCollection(name);
        }
        Search.Focus(FocusState.Programmatic);
        Refresh();
    }

    private void RemoveCollection(string name)
    {
        if (_filter == new ClipFilter.InCollection(name)) _filter = ClipFilter.Everything;
        _services.Settings.Update(nameof(SettingsData.Collections), s => s.Collections.Remove(name));
        _services.Store.RemoveCollection(name);
    }

    // MARK: - Asked by the cards

    internal bool IsSelected(object? item) => item is not null && ReferenceEquals(item, _selected);
    internal bool IsCopied(object? item) => item is not null && ReferenceEquals(item, _copied);
    internal int? ShortcutNumber(object? item) => _showsHints && item is not null && _numbers.TryGetValue(item, out var number) ? number : null;

    // MARK: - Doing things

    /// <summary>The click: a clip is copied, a download is opened.</summary>
    internal async void Choose(object item)
    {
        if (item is DownloadRecord record)
        {
            // An installer is shown, not run: one stray click shouldn't start a program.
            if (record.Kind == DownloadKind.App) ShowInFolder(record.Path);
            else OpenWithItsApp(record.Path);
            return;
        }
        if (item is not Clip clip || !await CopyAsync(clip)) return;
        ConfirmCopy(item);
    }

    private async void ConfirmCopy(object? item)
    {
        _copied = item;
        RenderStates();
        // Just long enough to see it, then out of the way of the paste.
        await Task.Delay(item is null ? 40 : 260);
        Close(giveBackFocus: true);
    }

    private async Task<bool> CopyAsync(Clip clip)
    {
        switch (clip.Kind)
        {
            case ClipKind.Image:
                if (FileStorage.PathOf(clip.ImageFilename) is not { } path || !File.Exists(path)) return false;
                return await Task.Run(async () => await ImageIngest.ForClipboardAsync(path) is { } picture && ClipboardWriter.WriteImage(picture.Png, picture.Dib));
            case ClipKind.File:
                var paths = clip.FilePaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
                return paths.Count > 0 && await Task.Run(() => ClipboardWriter.WriteFiles(paths));
            default:
                var text = _services.Store.FullText(clip);
                return await Task.Run(() => ClipboardWriter.WriteText(text));
        }
    }

    /// <summary>One value on its own: the words in a picture, or a colour in another notation.</summary>
    internal async void CopyText(string text)
    {
        if (await Task.Run(() => ClipboardWriter.WriteText(text))) ConfirmCopy(null);
    }

    internal void ToggleStar(Clip clip) => _services.Store.ToggleStar(clip);

    internal void Delete(object item)
    {
        HidePreview();
        if (ReferenceEquals(item, _selected)) SelectNeighbour();
        _removed.Add(item);
        _undoTimer.Stop();
        _undoTimer.Start();
        Refresh();
    }

    private void Undo()
    {
        if (_removed.Count == 0) return;
        _removed.RemoveAt(_removed.Count - 1);
        if (_removed.Count == 0) _undoTimer.Stop();
        Refresh();
    }

    /// <summary>Makes every pending removal real. Also called when the app quits.</summary>
    internal void FinishRemovals()
    {
        _undoTimer.Stop();
        if (_removed.Count == 0) return;
        var clips = _removed.OfType<Clip>().Select(c => c.Id).ToList();
        var downloads = _removed.OfType<DownloadRecord>().Select(r => r.Id).ToList();
        // Remove first, then stop hiding: the other way round the cards would flash back.
        _services.Store.Delete(clips);
        _services.Downloads.Forget(downloads);
        _removed.Clear();
        RefreshIfOpen();
    }

    internal void Look(object item)
    {
        if (item is Clip clip) ShowPreview(clip);
        else if (item is DownloadRecord record) ShowInFolder(record.Path);
    }

    internal void ShowInFolder(string path)
    {
        // With the item gone, its folder is the next best answer.
        if (File.Exists(path) || Directory.Exists(path)) Start("explorer.exe", $"/select,\"{path}\"");
        else if (Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder)) Start("explorer.exe", $"\"{folder}\"");
        Close(giveBackFocus: false);
    }

    private void OpenWithItsApp(string path)
    {
        if (!File.Exists(path)) return;
        Start(path);
        Close(giveBackFocus: false);
    }

    internal void OpenLink(Uri link)
    {
        Start(link.AbsoluteUri);
        Close(giveBackFocus: false);
    }

    private static void Start(string what, string arguments = "")
    {
        try { using var _ = Process.Start(new ProcessStartInfo(what, arguments) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception e) { Trace.TraceWarning($"Cache: {what} did not open — {e.Message}"); }
    }

    // MARK: - Right-click

    internal void ShowMenu(object item, FrameworkElement card, Windows.Foundation.Point at)
    {
        var menu = new MenuFlyout();
        if (item is Clip clip)
        {
            menu.Items.Add(MenuItem("Copy", () => Choose(clip)));
            if (!string.IsNullOrEmpty(clip.OcrText)) menu.Items.Add(MenuItem("Copy text in image", () => CopyText(clip.OcrText)));
            menu.Items.Add(MenuItem("Preview", () => ShowPreview(clip)));
            if (clip.Link is { } link) menu.Items.Add(MenuItem("Open link", () => OpenLink(link)));
            if (FolderPath(clip) is { } path) menu.Items.Add(MenuItem("Show in folder", () => ShowInFolder(path)));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem(clip.IsPinned ? "Unstar" : "Star", () => ToggleStar(clip)));

            var collections = new MenuFlyoutSubItem { Text = "Add to collection" };
            foreach (var name in _services.Settings.Current.Collections)
            {
                var entry = new ToggleMenuFlyoutItem { Text = name, IsChecked = clip.Category == name };
                entry.Click += (_, _) => _services.Store.SetCollection(clip, name);
                collections.Items.Add(entry);
            }
            if (collections.Items.Count > 0) collections.Items.Add(new MenuFlyoutSeparator());
            collections.Items.Add(MenuItem("New collection…", () => StartNaming(clip)));
            if (clip.Category is { } current) collections.Items.Add(MenuItem($"Remove from “{current}”", () => _services.Store.SetCollection(clip, null)));
            menu.Items.Add(collections);

            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Delete", () => Delete(clip)));
        }
        else if (item is DownloadRecord record)
        {
            if (record.Kind == DownloadKind.App) menu.Items.Add(MenuItem("Run", () => OpenWithItsApp(record.Path)));
            else menu.Items.Add(MenuItem("Open", () => OpenWithItsApp(record.Path)));
            menu.Items.Add(MenuItem("Show in folder", () => ShowInFolder(record.Path)));
            menu.Items.Add(MenuItem("Copy file", async () =>
            {
                if (await Task.Run(() => ClipboardWriter.WriteFiles(new[] { record.Path }))) ConfirmCopy(record);
            }));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Remove from Cache (keeps the file)", () => Delete(record)));
            menu.Items.Add(MenuItem("Move file to Recycle Bin", async () =>
            {
                try
                {
                    var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(record.Path);
                    await file.DeleteAsync(Windows.Storage.StorageDeleteOption.Default);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { Trace.TraceWarning(e.Message); }
                _services.Downloads.Refresh();
            }));
        }
        Track(menu);
        menu.ShowAt(card, at);
    }

    internal static string? FolderPath(Clip clip) =>
        clip.OriginalPath is { } original && File.Exists(original) ? original
        : clip.Kind == ClipKind.File ? clip.FilePaths.FirstOrDefault()
        : FileStorage.PathOf(clip.ImageFilename);

    private static MenuFlyoutItem MenuItem(string title, Action run)
    {
        var item = new MenuFlyoutItem { Text = title };
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>An open menu is a window of its own; the panel mustn't take that for the user leaving.</summary>
    private void Track(MenuFlyout menu)
    {
        menu.Opened += (_, _) => _openMenus++;
        menu.Closed += (_, _) => _openMenus = Math.Max(0, _openMenus - 1);
    }

    // MARK: - Words

    private string EmptyMessage()
    {
        if (OnDownloads)
        {
            return Search.Text.Trim().Length > 0 || _downloadFilter is not null
                ? "No downloads match."
                : "No downloads yet. What you download with any app shows up here, ready to drag where you need it.";
        }
        if (Search.Text.Trim().Length > 0) return $"Nothing matches “{Search.Text.Trim()}”. Search reads the text inside screenshots too.";
        if (_starredOnly) return "No starred clips here. Star a card to keep it through Clear History.";
        return _filter switch
        {
            ClipFilter.Screenshots => "No screenshots yet. Take one with Win+Shift+S.",
            ClipFilter.OfKind kind => $"No {kind.Kind.PluralName().ToLowerInvariant()} copied yet.",
            ClipFilter.InCollection collection => $"“{collection.Name}” is empty. Right-click a card to add it here.",
            _ => _services.Settings.Current.IsPaused
                ? "Capture is paused. Resume it with the play button."
                : $"Copy anything (text, links, colors, images) or take a screenshot, and it lands here. Press {_services.Settings.Current.Shortcut} to come back.",
        };
    }

    // MARK: - Buttons

    private void OnClipboardTab(object sender, RoutedEventArgs e) => Switch(Shelf.Clipboard);
    private void OnDownloadsTab(object sender, RoutedEventArgs e) => Switch(Shelf.Downloads);
    private void OnUndo(object sender, RoutedEventArgs e) => Undo();
    private void OnSettings(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings()
    {
        Close(giveBackFocus: false);
        _services.ShowSettings();
    }

    private void OnStarredOnly(object sender, RoutedEventArgs e)
    {
        _starredOnly = !_starredOnly;
        ShowFromTheStart();
    }

    private void OnPause(object sender, RoutedEventArgs e) => _services.Settings.Update(nameof(SettingsData.IsPaused), s => s.IsPaused = !s.IsPaused);

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (IsOpen) ShowFromTheStart();
    }

    private void Switch(Shelf shelf)
    {
        if (_shelf == shelf || (shelf == Shelf.Downloads && !_services.Settings.Current.ShowsDownloads)) return;
        _shelf = shelf;
        _isNaming = false;
        if (shelf == Shelf.Downloads) _unseenDownloads = 0;
        Search.Text = string.Empty;
        ShowFromTheStart();
    }
}

internal static class FontExtensions
{
    /// <summary>A Grid has no font of its own, but text inside it inherits one set this way.</summary>
    public static void FontFamilyFor(this FrameworkElement element, FontFamily font) => element.SetValue(Control.FontFamilyProperty, font);
}
