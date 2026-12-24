using Cache.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Cache.App;

/// <summary>What the panel and the settings share. Made once, at launch.</summary>
internal sealed record Services(
    AppSettings Settings, ClipStore Store, OcrService Ocr, CaptureService Capture, ScreenshotWatcher Screenshots, DownloadsWatcher Downloads)
{
    public Action ShowSettings { get; set; } = () => { };
    public Func<string, bool> SetShortcut { get; set; } = _ => true;
    public bool ShortcutWorks { get; set; } = true;
}

/// <summary>Builds everything at launch and keeps it for the life of the app.</summary>
public partial class App : Application
{
    private readonly string _name;
    private readonly bool _startsQuietly;
    private HostWindow? _host;
    private Dot? _dot;
    private Services? _services;
    private PanelWindow? _panel;
    private SettingsWindow? _settingsWindow;
    private DispatcherQueueTimer? _clipboardTimer;
    private (SourceApp? App, bool HasOwner) _copiedFrom;
    private int _finishedTogether;
    private DateTimeOffset _lastDownloadAt;

    public App(string name, bool startsQuietly)
    {
        _name = name;
        _startsQuietly = startsQuietly;
        InitializeComponent();
        // Closing Settings closes a window, not the app.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            // One failed click shouldn't end an app that is keeping your clipboard.
            Log(e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { Start(); }
        catch (Exception e)
        {
            // Half started, it would have no window and no icon, and would keep
            // the next launch from working.
            Log(e);
            Native.MessageBox(IntPtr.Zero, $"Cache could not start.\n\n{e.Message}\n\nThe details are in {Path.Combine(FileStorage.Root, "LastError.txt")}.", "Cache", Native.MB_ICONERROR);
            Environment.Exit(1);
        }
    }

    private void Start()
    {
        var settings = new AppSettings();
        var store = new ClipStore(settings);
        var ocr = new OcrService(Environment.ProcessPath!);
        var services = _services = new Services(settings, store, ocr, new CaptureService(store, settings, ocr), new ScreenshotWatcher(settings), new DownloadsWatcher(settings));
        var queue = DispatcherQueue.GetForCurrentThread();
        var host = _host = new HostWindow(_name);
        var panel = _panel = new PanelWindow(services);

        ocr.Recognized += (id, text) => queue.TryEnqueue(() => store.SetOcrText(id, text));
        store.Captured += Confirm;
        services.Screenshots.Found += (path, taken) => _ = services.Capture.FileScreenshotAsync(path, taken);
        services.Downloads.Arrived += Confirm;
        services.ShowSettings = ShowSettings;
        services.SetShortcut = shortcut => services.ShortcutWorks = host.SetShortcut(shortcut);
        settings.Changed += SettingChanged;

        host.ClipboardChanged += ClipboardChanged;
        host.ShortcutPressed += panel.Toggle;
        host.OpenRequested += () => panel.Open(takeFocus: true, fromTaskbar: true);
        host.QuitRequested += Quit;
        // Windows says so for many reasons, and making a dot could be one of them.
        host.DisplaysChanged += () => { if (_dot is { IsInPlace: false }) PlaceDot(); };
        host.TaskbarRestarted += PlaceDot;
        panel.HasClosed += () => _dot?.IgnorePointerAlreadyHere();
        host.TrayMenu = TrayMenu;

        // Apps often write the clipboard in several steps, each with its own
        // notice. This waits for the last of them.
        _clipboardTimer = queue.CreateTimer();
        _clipboardTimer.Interval = TimeSpan.FromMilliseconds(80);
        _clipboardTimer.IsRepeating = false;
        _clipboardTimer.Tick += (_, _) => _ = services.Capture.FileClipboardAsync(_copiedFrom.App, _copiedFrom.HasOwner);

        services.SetShortcut(settings.Current.Shortcut);
        UpdateTray();
        services.Screenshots.Sync();
        services.Downloads.Sync();
        PlaceDot();
        services.Capture.ReadOlderPictures();
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
            queue.TryEnqueue(store.SweepOrphans);
            // Right after signing in, the taskbar can be too busy to take the icon.
            queue.TryEnqueue(UpdateTray);
        });

        if (_startsQuietly && settings.Current.HasOpenedBefore) return;
        if (!settings.Current.HasOpenedBefore) settings.Update(nameof(SettingsData.HasOpenedBefore), s => s.HasOpenedBefore = true);
        panel.Open(takeFocus: true, fromTaskbar: true);
    }

    // MARK: - Something happened

    private void ClipboardChanged()
    {
        // Asked now, while the app that copied is still the one in front.
        _copiedFrom = (SourceAppFinder.Current(), SourceAppFinder.ClipboardHasOwner);
        _clipboardTimer!.Stop();
        _clipboardTimer.Start();
    }

    private void Confirm(Clip clip)
    {
        _panel!.ClipArrived(clip);
        if (!_services!.Settings.Current.ShowsCopyPeek) return;

        Brush? color = clip.Kind == ClipKind.Color && ClipColor.Parse(clip.Text) is { } parsed ? Paint.Of(parsed) : null;
        Func<Task<ImageSource?>>? picture = FileStorage.PathOf(clip.ThumbnailFilename) is { } path ? () => Pictures.FileAsync(path) : null;
        _panel.ShowPeek(clip.IsScreenshot ? "Saved" : "Copied", clip.IsScreenshot ? Glyphs.Screenshot : Glyphs.For(clip.Kind), color, picture);
    }

    private void Confirm(DownloadRecord record)
    {
        _panel!.DownloadArrived();
        if (!_services!.Settings.Current.ShowsDownloadPeek) return;
        // A batch finishing together reads "3 downloaded", not three flashes.
        _finishedTogether = DateTimeOffset.Now - _lastDownloadAt < TimeSpan.FromSeconds(1.6) ? _finishedTogether + 1 : 1;
        _lastDownloadAt = DateTimeOffset.Now;
        _panel.ShowPeek(_finishedTogether > 1 ? $"{_finishedTogether} downloaded" : "Downloaded", Glyphs.Download, null, () => Pictures.IconAsync(record.Path, 48));
    }

    private void SettingChanged(string name)
    {
        var services = _services!;
        switch (name)
        {
            case nameof(SettingsData.IsPaused): UpdateTray(); break;
            case nameof(SettingsData.Shortcut):
                services.SetShortcut(services.Settings.Current.Shortcut);
                UpdateTray();
                break;
            case nameof(SettingsData.CapturesScreenshots) or nameof(SettingsData.ScreenshotFolder):
                services.Screenshots.Sync();
                break;
            case nameof(SettingsData.ShowsDownloads) or nameof(SettingsData.DownloadFolders): services.Downloads.Sync(); break;
            case nameof(SettingsData.HistoryLimit): services.Store.ApplyHistoryLimit(); break;
            case nameof(SettingsData.ShowsDot): PlaceDot(); break;
        }
    }

    private void PlaceDot()
    {
        _dot?.Dispose();
        // Opened by the pointer alone, the panel leaves with the pointer. Clicked, it stays until you are done.
        _dot = _services!.Settings.Current.ShowsDot ? new Dot(isClick => _panel!.Open(takeFocus: isClick)) : null;
    }

    // MARK: - Tray

    private void UpdateTray()
    {
        var services = _services!;
        _host!.ShowTrayIcon(services.Settings.Current.IsPaused ? "Cache (paused)" : services.ShortcutWorks ? $"Cache ({services.Settings.Current.Shortcut})" : "Cache");
    }

    private IReadOnlyList<HostWindow.TrayItem?> TrayMenu()
    {
        var settings = _services!.Settings;
        return new List<HostWindow.TrayItem?>
        {
            new("Open Cache", () => _panel!.Open(takeFocus: true, fromTaskbar: true)),
            new("Pause capture", () => settings.Update(nameof(SettingsData.IsPaused), s => s.IsPaused = !s.IsPaused), settings.Current.IsPaused),
            new("Settings", ShowSettings),
            null,
            new("Quit Cache", Quit),
        };
    }

    private void ShowSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_services!);
            // Not kept: Settings is opened rarely and its window isn't small.
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Show();
    }

    // MARK: - Leaving

    private void Quit()
    {
        // A delete still waiting out its Undo is final once the app quits.
        _panel?.FinishRemovals();
        _dot?.Dispose();
        _host?.Dispose();
        _services?.Screenshots.Dispose();
        _services?.Downloads.Dispose();
        _services?.Store.Dispose();
        // Everything is saved and closed. Taking the windows apart one by one
        // would only keep an installer waiting.
        Environment.Exit(0);
    }

    /// <summary>The last error, kept beside the history so it can be sent if someone wants to. It never leaves on its own.</summary>
    private static void Log(Exception? error)
    {
        try { File.WriteAllText(Path.Combine(FileStorage.Root, "LastError.txt"), $"{DateTime.Now:s}{Environment.NewLine}{error}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Nowhere to write it. */ }
    }
}
