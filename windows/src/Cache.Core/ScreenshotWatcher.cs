namespace Cache.Core;

/// <summary>
/// Notices screenshots the moment Windows saves them. Snipping Tool and
/// Win+PrtScn both save into the Screenshots folder, and Windows says where
/// that is, so a moved folder is followed.
///
/// Create it, and call it, on the UI thread. <see cref="Found"/> is raised there too.
/// </summary>
public sealed class ScreenshotWatcher : IDisposable
{
    public enum Status { Off, Watching, FolderMissing }

    private readonly AppSettings _settings;
    private readonly SynchronizationContext _ui;
    private FileSystemWatcher? _watcher;

    public Status Current { get; private set; } = Status.Off;
    public string Folder => _settings.Current.ScreenshotFolder ?? KnownFolders.Screenshots;

    /// <summary>A new screenshot, finished and ready to read: its path, and when it was taken.</summary>
    public event Action<string, DateTimeOffset>? Found;

    public ScreenshotWatcher(AppSettings settings)
    {
        _settings = settings;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
    }

    /// <summary>Matches the watcher to the settings and the folder, and files what was taken while Cache wasn't running.</summary>
    public void Sync()
    {
        var folder = Folder;
        if (!_settings.Current.CapturesScreenshots)
        {
            Stop();
            Current = Status.Off;
            return;
        }
        if (_watcher is not null && Current == Status.Watching && _watcher.Path == folder && Directory.Exists(folder)) return;

        Stop();
        if (Directory.Exists(folder))
        {
            _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName };
            _watcher.Created += (_, e) => Look(e.FullPath);
            _watcher.Renamed += (_, e) => Look(e.FullPath);
            _watcher.EnableRaisingEvents = true;
            Current = Status.Watching;
            CatchUp(folder);
            return;
        }

        // Windows makes the folder with the first screenshot. Wait for it.
        Current = Status.FolderMissing;
        if (Path.GetDirectoryName(folder) is { } parent && Directory.Exists(parent))
        {
            _watcher = new FileSystemWatcher(parent) { NotifyFilter = NotifyFilters.DirectoryName };
            FileSystemEventHandler appeared = (_, e) =>
            {
                if (string.Equals(e.FullPath, folder, StringComparison.OrdinalIgnoreCase)) _ui.Post(_ => Sync(), null);
            };
            _watcher.Created += appeared;
            _watcher.Renamed += (s, e) => appeared(s, e);
            _watcher.EnableRaisingEvents = true;
        }
    }

    private void CatchUp(string folder)
    {
        // Nothing older than the last one filed; on the first run, nothing older than now.
        var since = _settings.Current.LastScreenshotFiledAt;
        if (since is null)
        {
            // A folder that appeared a moment ago appeared because of a screenshot.
            since = DateTimeOffset.UtcNow.AddSeconds(-10);
            _settings.Update(nameof(SettingsData.LastScreenshotFiledAt), s => s.LastScreenshotFiledAt = since);
        }
        _ = Task.Run(() =>
        {
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles()
                    .Where(f => f.CreationTimeUtc > since.Value.UtcDateTime.AddMilliseconds(500) && FileTypes.IsImage(f.Name))
                    .OrderBy(f => f.CreationTimeUtc).TakeLast(50)) Look(file.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Nothing to catch up on. */ }
        });
    }

    private void Look(string path)
    {
        if (!FileTypes.IsImage(path)) return;
        _ = Task.Run(async () =>
        {
            // The notice arrives when the file is created, before it is written.
            for (var attempt = 0; attempt < 50; attempt++)
            {
                try
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    {
                        if (stream.Length > 0)
                        {
                            var taken = new DateTimeOffset(File.GetCreationTimeUtc(path), TimeSpan.Zero);
                            _ui.Post(_ => Found?.Invoke(path, taken), null);
                            return;
                        }
                    }
                }
                catch (FileNotFoundException) { return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Still being written. */ }
                await Task.Delay(100).ConfigureAwait(false);
            }
        });
    }

    private void Stop()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    public void Dispose() => Stop();
}
