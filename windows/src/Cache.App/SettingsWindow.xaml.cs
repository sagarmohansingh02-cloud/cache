using System.Reflection;
using Cache.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Cache.App;

/// <summary>
/// Settings, laid out the way Windows' own are: a heading, then rows, each with
/// its control on the right.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private readonly Services _services;
    private readonly IntPtr _hwnd;
    private Windows.Graphics.RectInt32? _opensAt;

    private SettingsData Saved => _services.Settings.Current;

    internal SettingsWindow(Services services)
    {
        _services = services;
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Bar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Cache.ico"));
        BarIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Cache.ico")));

        Native.GetCursorPos(out var pointer);
        var monitor = Native.MonitorFromPoint(pointer, 2);
        var scale = Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        var area = DisplayArea.GetFromPoint(new Windows.Graphics.PointInt32(pointer.X, pointer.Y), DisplayAreaFallback.Nearest).WorkArea;
        int width = Math.Min((int)(600 * scale), area.Width), height = Math.Min((int)(620 * scale), area.Height * 4 / 5);
        _opensAt = new(area.X + ((area.Width - width) / 2), area.Y + ((area.Height - height) / 2), width, height);
        AppWindow.MoveAndResize(_opensAt.Value);

        Build();
        _services.Settings.Changed += Rebuild;
        Closed += (_, _) => _services.Settings.Changed -= Rebuild;
    }

    public void Show()
    {
        Activate();
        // On a screen with another scale, Windows resizes the window as it arrives there. This has the last word, once.
        if (_opensAt is { } place && (AppWindow.Size.Width != place.Width || AppWindow.Size.Height != place.Height)) AppWindow.MoveAndResize(place);
        _opensAt = null;
        Native.SetForegroundWindow(_hwnd);
    }

    /// <summary>Only for changes that add or remove rows. The others already show what was just clicked.</summary>
    private void Rebuild(string name)
    {
        if (name is nameof(SettingsData.CapturesScreenshots) or nameof(SettingsData.ScreenshotFolder) or nameof(SettingsData.ShowsDownloads)
            or nameof(SettingsData.DownloadFolders) or nameof(SettingsData.IgnoredApps) or nameof(SettingsData.Shortcut)) DispatcherQueue.TryEnqueue(Build);
    }

    private void Build()
    {
        Sections.Children.Clear();

        Heading("General");
        Row("Open Cache when I sign in", null, Switch(LaunchAtSignIn.IsEnabled, on => LaunchAtSignIn.Set(on)));
        Row("Shortcut", _services.ShortcutWorks ? "Opens Cache from any app." : "Another app is using this one. Choose a different shortcut.",
            Choices(Shortcuts.Choices, Saved.Shortcut, value => _services.Settings.Update(nameof(SettingsData.Shortcut), s => s.Shortcut = value)));
        Row("Open at the top of the screen", "Rest the pointer on the middle of the top edge and Cache drops down.",
            Bound(nameof(SettingsData.OpensAtTopEdge), s => s.OpensAtTopEdge, (s, on) => s.OpensAtTopEdge = on));
        Row("Show when something is copied", "A small tab at the top of the screen, for a moment.",
            Bound(nameof(SettingsData.ShowsCopyPeek), s => s.ShowsCopyPeek, (s, on) => s.ShowsCopyPeek = on));

        Heading("Screenshots");
        Row("Save new screenshots", _services.Ocr.IsAvailable
                ? "The text in each one is read on this PC, so you can search for it."
                : "Text can't be read yet: Windows has no text recognition language installed. Add one in Settings, Time & language, Language & region.",
            Bound(nameof(SettingsData.CapturesScreenshots), s => s.CapturesScreenshots, (s, on) => s.SwitchScreenshots(on)));
        if (Saved.CapturesScreenshots)
        {
            var isMissing = _services.Screenshots.Current == ScreenshotWatcher.Status.FolderMissing;
            Row("Folder", isMissing ? $"{_services.Screenshots.Folder}\nWindows makes this folder with your first saved screenshot." : _services.Screenshots.Folder, Buttons(
                Saved.ScreenshotFolder is null ? null : ("Use Windows' folder", () => _services.Settings.Update(nameof(SettingsData.ScreenshotFolder), s => s.ScreenshotFolder = null)),
                ("Choose…", async () =>
                {
                    if (await ChooseFolderAsync() is { } folder) _services.Settings.Update(nameof(SettingsData.ScreenshotFolder), s => s.ScreenshotFolder = folder);
                })));
        }

        Heading("Downloads");
        Row("Show downloads", "Windows marks files that come from the internet, so Cache finds them in any of your folders. It keeps where each file is, never a copy.",
            Bound(nameof(SettingsData.ShowsDownloads), s => s.ShowsDownloads, (s, on) => s.ShowsDownloads = on));
        if (Saved.ShowsDownloads)
        {
            Row("Show when a download finishes", null, Bound(nameof(SettingsData.ShowsDownloadPeek), s => s.ShowsDownloadPeek, (s, on) => s.ShowsDownloadPeek = on));
            foreach (var folder in Saved.DownloadFolders)
            {
                Row(Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } name ? name : folder, folder,
                    Buttons(("Stop watching", () => _services.Settings.Update(nameof(SettingsData.DownloadFolders), s => s.DownloadFolders.Remove(folder)))));
            }
            Row("Watch another folder", "For an app that leaves no mark on what it saves. Anything new in the folder shows up.", Buttons(("Add folder…", async () =>
            {
                if (await ChooseFolderAsync() is { } folder && !Saved.DownloadFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                    _services.Settings.Update(nameof(SettingsData.DownloadFolders), s => s.DownloadFolders.Add(folder));
            })));
            var count = _services.Downloads.Records.Count;
            Row(count == 1 ? "1 download on the shelf" : $"{count} downloads on the shelf", "Clearing the shelf leaves every file where it is.",
                Buttons(("Clear all", async () =>
                {
                    if (!await ConfirmAsync("Clear the downloads shelf?", "Nothing is deleted: every file stays where it was saved.", "Clear all")) return;
                    _services.Downloads.ClearAll();
                    Build();
                })));
        }

        Heading("Capture");
        Row("Pause capture", "Nothing new is kept until you switch this off.", Bound(nameof(SettingsData.IsPaused), s => s.IsPaused, (s, on) => s.IsPaused = on));
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var kind in Enum.GetValues<ClipKind>())
        {
            var box = new CheckBox { Content = kind.PluralName(), IsChecked = Saved.IgnoredKinds.Contains(kind.ToStorageValue()), MinWidth = 0, Margin = new Thickness(0, 0, 12, 0) };
            box.Click += (_, _) => _services.Settings.Update(nameof(SettingsData.IgnoredKinds), s =>
            {
                s.IgnoredKinds.Remove(kind.ToStorageValue());
                if (box.IsChecked == true) s.IgnoredKinds.Add(kind.ToStorageValue());
            });
            kinds.Children.Add(box);
        }
        Row("Never save", "Kinds of content Cache should skip.", kinds, isWide: true);
        foreach (var path in Saved.IgnoredApps)
        {
            Row(SourceAppFinder.NameOf(path) ?? Path.GetFileName(path), "Nothing copied from this app is kept.",
                Buttons(("Stop ignoring", () => _services.Settings.Update(nameof(SettingsData.IgnoredApps), s => s.IgnoredApps.Remove(path)))));
        }
        var add = new DropDownButton { Content = "Add app" };
        var apps = new MenuFlyout();
        foreach (var app in _services.Store.RecentSources().Where(a => !Saved.IgnoredApps.Exists(p => SourceAppFinder.IsSameApp(p, a.Path!))).Take(20))
        {
            var item = new MenuFlyoutItem { Text = app.Name ?? app.Path };
            item.Click += (_, _) => Ignore(app.Path!);
            apps.Items.Add(item);
        }
        if (apps.Items.Count > 0) apps.Items.Add(new MenuFlyoutSeparator());
        var browse = new MenuFlyoutItem { Text = "Choose…" };
        browse.Click += async (_, _) => { if (await ChooseAppAsync() is { } path) Ignore(path); };
        apps.Items.Add(browse);
        add.Flyout = apps;
        Row("Ignore an app", "A bank's app, say, or private notes. What a password manager marks as private is already skipped.", add);

        Heading("History");
        Row("Keep up to", "The oldest clips go first. Starred clips always stay.",
            Choices(AppSettings.HistoryLimitOptions.Select(n => $"{n:N0} clips").ToArray(), $"{Saved.HistoryLimit:N0} clips",
                value => _services.Settings.Update(nameof(SettingsData.HistoryLimit), s => s.HistoryLimit = AppSettings.HistoryLimitOptions.First(n => $"{n:N0} clips" == value))));
        var clearable = _services.Store.UnstarredCount;
        Row("Clear history", clearable == 1 ? "1 clip that isn't starred." : $"{clearable:N0} clips that aren't starred.", Buttons(("Clear history", async () =>
        {
            if (!await ConfirmAsync("Clear history?", "Every clip that isn't starred is removed, with its saved pictures. This can't be undone.", "Clear history")) return;
            _services.Store.ClearHistory();
            Build();
        })));

        Heading("Privacy");
        Note(Glyphs.Lock, "What a password manager marks as private is skipped before it is read. A password copied from a web page or a text file isn't marked, so delete its card if you copy one.");
        Note(Glyphs.Folder, $"Everything stays on this PC, in {FileStorage.Root}.");
        Note(Glyphs.Check, "No account, no sync, no analytics and no network requests.");

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        Sections.Children.Add(new TextBlock { Text = $"Version {version?.ToString(3)}", Margin = new Thickness(2, 24, 0, 0), Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.6 });
    }

    private void Ignore(string path) => _services.Settings.Update(nameof(SettingsData.IgnoredApps), s =>
    {
        if (!s.IgnoredApps.Exists(p => SourceAppFinder.IsSameApp(p, path))) s.IgnoredApps.Add(path);
    });

    // MARK: - Pieces

    private static Brush Themed(string key) => (Brush)Application.Current.Resources[key];
    private static Style TextStyle(string key) => (Style)Application.Current.Resources[key];

    private void Heading(string text)
    {
        var heading = new TextBlock { Text = text, Style = TextStyle("BodyStrongTextBlockStyle"), Margin = new Thickness(2, 20, 0, 4) };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        Sections.Children.Add(heading);
    }

    private void Row(string title, string? detail, FrameworkElement control, bool isWide = false)
    {
        var row = new Grid { Padding = new Thickness(16, 12, 16, 12), MinHeight = 60, ColumnSpacing = 16, RowSpacing = 6, CornerRadius = new CornerRadius(6), Background = Themed("CardBackgroundFillColorDefaultBrush"), BorderBrush = Themed("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition());
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        words.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (detail is not null) words.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Style = TextStyle("CaptionTextBlockStyle"), Foreground = Themed("TextFillColorSecondaryBrush") });
        row.Children.Add(words);

        if (AutomationProperties.GetName(control).Length == 0 && control is ToggleSwitch or ComboBox) AutomationProperties.SetName(control, title);
        control.VerticalAlignment = VerticalAlignment.Center;
        if (isWide)
        {
            Grid.SetRow(control, 1);
            Grid.SetColumnSpan(control, 2);
        }
        else Grid.SetColumn(control, 1);
        row.Children.Add(control);
        Sections.Children.Add(row);
    }

    private void Note(string glyph, string text)
    {
        var note = new Grid { ColumnSpacing = 12, Margin = new Thickness(2, 6, 0, 6) };
        note.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        note.ColumnDefinitions.Add(new ColumnDefinition());
        note.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) });
        var words = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Themed("TextFillColorSecondaryBrush") };
        Grid.SetColumn(words, 1);
        note.Children.Add(words);
        Sections.Children.Add(note);
    }

    private static ToggleSwitch Switch(bool isOn, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { IsOn = isOn, OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0 };
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return toggle;
    }

    private ToggleSwitch Bound(string name, Func<SettingsData, bool> read, Action<SettingsData, bool> write) =>
        Switch(read(Saved), on => { if (read(Saved) != on) _services.Settings.Update(name, s => write(s, on)); });

    private static ComboBox Choices(IReadOnlyList<string> options, string selected, Action<string> chosen)
    {
        var box = new ComboBox { ItemsSource = options, SelectedItem = selected, MinWidth = 150 };
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is string value && value != selected) chosen(value); };
        return box;
    }

    private static StackPanel Buttons(params (string Title, Action Run)?[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in items)
        {
            if (item is not { } button) continue;
            var control = new Button { Content = button.Title };
            control.Click += (_, _) => button.Run();
            row.Children.Add(control);
        }
        return row;
    }

    private async Task<bool> ConfirmAsync(string title, string detail, string action)
    {
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = title, Content = detail, PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task<string?> ChooseFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        return (await picker.PickSingleFolderAsync())?.Path is { Length: > 0 } path ? path : null;
    }

    private async Task<string?> ChooseAppAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add(".exe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        return (await picker.PickSingleFileAsync())?.Path is { Length: > 0 } path ? path : null;
    }
}
