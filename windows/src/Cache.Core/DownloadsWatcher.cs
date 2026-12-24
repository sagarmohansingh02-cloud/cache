using System.Text.Json;
using System.Threading.Channels;

namespace Cache.Core;

/// <summary>
/// Finds downloads from any app, wherever they are saved.
///
/// Windows tells it about every new file in your own folders. Each is turned
/// away in microseconds unless it carries the mark of a download, or it landed
/// in Downloads or a folder you named. What is kept is only where each file is.
///
/// Create it, and call it, on the UI thread. The looking happens on another.
/// </summary>
public sealed class DownloadsWatcher : IDisposable
{
    private const int MaxRecords = 300;

    /// <summary>Long enough for a browser to rename its temporary file and write the mark.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(700);

    private readonly AppSettings _settings;
    private readonly string _path;
    private readonly SynchronizationContext _ui;
    private readonly List<DownloadRecord> _records;
    /// <summary>Taken off the shelf lately. Opening such a file rewrites its attributes, which must not bring it back.</summary>
    private readonly Dictionary<FileIdentity, DateTimeOffset> _removed = [];
    private Session? _session;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<DownloadRecord> Records => _records;

    public event Action? Changed;
    public event Action<DownloadRecord>? Arrived;

    /// <summary>The tests watch folders of their own instead of yours.</summary>
    internal (string Downloads, string[] Roots)? PlacesForTests { get; init; }

    private string DownloadsFolder => PlacesForTests?.Downloads ?? KnownFolders.Downloads;

    public DownloadsWatcher(AppSettings settings, string? path = null)
    {
        _settings = settings;
        _path = path ?? FileStorage.Downloads;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
        _records = Load(_path);
    }

    // MARK: - Running

    /// <summary>Starts, stops or restarts to match the settings.</summary>
    public void Sync()
    {
        _session?.Dispose();
        _session = null;
        if (!_settings.Current.ShowsDownloads) return;

        _session = new Session(this, DownloadsFolder, [.. _settings.Current.DownloadFolders], PlacesForTests?.Roots);
        if (!File.Exists(_path)) SeedFromDownloads();
        Refresh();
    }

    public void Dispose()
    {
        _session?.Dispose();
        _session = null;
    }

    /// <summary>The first time, the shelf starts with what is already in Downloads from the last month.</summary>
    private void SeedFromDownloads()
    {
        var folder = DownloadsFolder;
        _ = Task.Run(() =>
        {
            var found = new List<DownloadRecord>();
            try
            {
                var recent = new DirectoryInfo(folder).EnumerateFiles()
                    .Where(f => f.Length > 0 && f.CreationTimeUtc > DateTime.UtcNow.AddDays(-30) && IsWorthALook(f.FullName) && !IsHidden(f))
                    .OrderByDescending(f => f.CreationTimeUtc).Take(50);
                foreach (var file in recent)
                {
                    found.Add(new DownloadRecord
                    {
                        Path = file.FullName,
                        AddedAt = file.CreationTimeUtc,
                        ByteSize = file.Length,
                        Site = DownloadMarks.Read(file.FullName).Site,
                        Identity = FileIdentity.Of(file.FullName),
                    });
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* No Downloads folder: nothing to start with. */ }

            _ui.Post(_ =>
            {
                foreach (var record in found.Where(r => !_records.Exists(known => SamePath(known.Path, r.Path)))) _records.Add(record);
                _records.Sort((a, b) => b.AddedAt.CompareTo(a.AddedAt));
                Save();
                Changed?.Invoke();
            }, null);
        });
    }

    /// <summary>Follows files that were moved or renamed, and forgets the ones that are gone.</summary>
    public void Refresh()
    {
        var known = _records.Select(r => (Record: r, r.Path, r.Identity)).ToList();
        _ = Task.Run(() =>
        {
            var moved = new List<(DownloadRecord Record, string From, string? To)>();
            foreach (var (record, path, identity) in known)
            {
                if (File.Exists(path)) continue;
                var now = identity?.Locate(path);
                // An unplugged drive isn't a deleted file.
                if (now is null && !Directory.Exists(Path.GetPathRoot(path))) continue;
                moved.Add((record, path, now));
            }
            if (moved.Count == 0) return;
            _ui.Post(_ =>
            {
                foreach (var (record, from, to) in moved)
                {
                    if (record.Path != from) continue;
                    if (to is null) _records.Remove(record);
                    else record.Path = to;
                }
                Save();
                Changed?.Invoke();
            }, null);
        });
    }

    // MARK: - Taking things off the shelf

    /// <summary>Off the shelf only. The files stay where they are.</summary>
    public void Forget(IEnumerable<Guid> ids)
    {
        var gone = ids.ToHashSet();
        foreach (var record in _records.Where(r => gone.Contains(r.Id)))
        {
            if (record.Identity is { } identity) _removed[identity] = DateTimeOffset.UtcNow;
        }
        if (_records.RemoveAll(r => gone.Contains(r.Id)) == 0) return;
        Save();
        Changed?.Invoke();
    }

    public void ClearAll() => Forget([.. _records.Select(r => r.Id)]);

    // MARK: - Arrivals

    private sealed record Candidate(string Path, long Size, DateTime WrittenAt, FileIdentity? Identity, DownloadMarks Marks);

    private void Add(Candidate file)
    {
        foreach (var old in _removed.Where(r => DateTimeOffset.UtcNow - r.Value > TimeSpan.FromDays(1)).Select(r => r.Key).ToList()) _removed.Remove(old);
        if (file.Identity is { } identity && _removed.ContainsKey(identity)) return;

        var known = _records.Find(r => SamePath(r.Path, file.Path) || (file.Identity is not null && r.Identity == file.Identity));
        if (known is not null && known.Identity == file.Identity)
        {
            if (known.Path == file.Path && known.ByteSize == file.Size) return;
            (known.Path, known.ByteSize) = (file.Path, file.Size);
            Save();
            Changed?.Invoke();
            return;
        }
        // Copying a download copies its mark, and its date with it. A second
        // download of the same file would be dated now.
        if (known is null && file.Marks.IsDownload && _records.Exists(r => r.ByteSize == file.Size && r.Site == file.Marks.Site
                && File.Exists(r.Path) && (File.GetLastWriteTimeUtc(r.Path) - file.WrittenAt).Duration() < TimeSpan.FromSeconds(2))) return;

        // The same name, downloaded again over the old file.
        if (known is not null) _records.Remove(known);
        var record = new DownloadRecord
        {
            Path = file.Path,
            AddedAt = DateTimeOffset.UtcNow,
            ByteSize = file.Size,
            Site = file.Marks.Site,
            Identity = file.Identity,
        };
        _records.Insert(0, record);
        if (_records.Count > MaxRecords) _records.RemoveRange(MaxRecords, _records.Count - MaxRecords);
        Save();
        Changed?.Invoke();
        Arrived?.Invoke(record);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // MARK: - Looking

    /// <summary>The questions a path alone can answer. No disk is touched.</summary>
    internal static bool IsWorthALook(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0 || name[0] is '.' or '~' || FileTypes.IsPartial(path)) return false;
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return false;
        return !path.Contains(@"\.", StringComparison.Ordinal)
            && !path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)
            && !path.Contains(@"\node_modules\", StringComparison.OrdinalIgnoreCase)
            && !path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHidden(FileInfo file)
    {
        // 0x400000: a cloud file that isn't on this PC. Looking inside would download it.
        const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;
        return (file.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Temporary | FileAttributes.Offline | RecallOnDataAccess)) != 0;
    }

    /// <summary>One run of the watcher: its folders, and the queue between Windows' notices and the looking.</summary>
    private sealed class Session : IDisposable
    {
        private readonly DownloadsWatcher _owner;
        private readonly string _downloads;
        private readonly string[] _added;
        private readonly List<FileSystemWatcher> _watchers = [];
        private readonly CancellationTokenSource _stop = new();
        private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
        private readonly Channel<(string Path, long DueAt, int Attempt)> _queue =
            Channel.CreateBounded<(string, long, int)>(new BoundedChannelOptions(20_000) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
        private int _refreshIsDue;

        public Session(DownloadsWatcher owner, string downloads, string[] added, string[]? roots)
        {
            _owner = owner;
            _downloads = downloads;
            _added = added;
            foreach (var root in roots ?? [.. Roots(downloads, added)]) Watch(root);
            _ = Task.Run(LookAsync);
        }

        /// <summary>
        /// Your own folders and other built-in drives. Not AppData, where apps
        /// write all day long and nothing is ever downloaded for you to find,
        /// and not external drives: Windows won't eject one that is watched.
        /// </summary>
        private static List<string> Roots(string downloads, string[] added)
        {
            var wanted = new List<string> { downloads };
            wanted.AddRange(added);
            foreach (var folder in new[]
            {
                Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic,
            }) wanted.Add(Environment.GetFolderPath(folder));

            try
            {
                var profile = new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                wanted.AddRange(profile.EnumerateDirectories()
                    .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0 && !d.Name.StartsWith('.'))
                    .Select(d => d.FullName));
                var system = Path.GetPathRoot(Environment.SystemDirectory);
                wanted.AddRange(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.Name != system && !ExternalDrive.Is(d.Name)).Select(d => d.Name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The named folders are still watched. */ }

            // A folder inside another that is watched would be reported twice.
            var roots = new List<string>();
            foreach (var path in wanted.Where(p => p.Length > 0 && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p.Length))
            {
                if (!roots.Exists(r => IsInside(path, r))) roots.Add(path);
            }
            return roots;
        }

        private static bool IsInside(string path, string folder) =>
            path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        private void Watch(string root)
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                };
                watcher.Created += (_, e) => Enqueue(e.FullPath);
                watcher.Renamed += (_, e) => { Enqueue(e.FullPath); RefreshSoon(); };
                watcher.Deleted += (_, _) => RefreshSoon();
                // Windows drops notices when thousands arrive at once. Look at what matters by hand.
                watcher.Error += (_, _) => { EnqueueRecent(); RefreshSoon(); };
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"Cache: {root} can't be watched — {e.Message}");
            }
        }

        private void Enqueue(string path, int attempt = 0, TimeSpan? delay = null)
        {
            if (!IsWorthALook(path)) return;
            lock (_queued)
            {
                if (!_queued.Add(path)) return;
            }
            if (!_queue.Writer.TryWrite((path, Environment.TickCount64 + (long)(delay ?? Settle).TotalMilliseconds, attempt)))
            {
                lock (_queued) _queued.Remove(path);
            }
        }

        private void EnqueueRecent()
        {
            try
            {
                foreach (var file in new DirectoryInfo(_downloads).EnumerateFiles().Where(f => f.CreationTimeUtc > DateTime.UtcNow.AddMinutes(-2))) Enqueue(file.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Nothing to look at. */ }
        }

        /// <summary>A second's pause turns a folder full of deletes into one look at the shelf.</summary>
        private void RefreshSoon()
        {
            if (Interlocked.Exchange(ref _refreshIsDue, 1) == 1) return;
            _ = Task.Delay(1_000, _stop.Token).ContinueWith(_ =>
            {
                Interlocked.Exchange(ref _refreshIsDue, 0);
                _owner._ui.Post(_ => { if (_owner._session == this) _owner.Refresh(); }, null);
            }, _stop.Token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }

        private async Task LookAsync()
        {
            try
            {
                await foreach (var (path, dueAt, attempt) in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
                {
                    var wait = dueAt - Environment.TickCount64;
                    if (wait > 0) await Task.Delay((int)wait, _stop.Token).ConfigureAwait(false);
                    lock (_queued) _queued.Remove(path);
                    Look(path, attempt);
                }
            }
            catch (OperationCanceledException) { /* Stopped. */ }
        }

        private void Look(string path, int attempt)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || IsHidden(file)) return;

                var marks = DownloadMarks.Read(path);
                var isExpectedHere = SamePath(file.DirectoryName ?? string.Empty, _downloads) || _added.Any(a => IsInside(path, a));
                if (!marks.IsDownload && !isExpectedHere) return;

                // Empty, or still held by the app writing it: not finished. Ask again, less and less often.
                if (file.Length == 0 || IsBeingWritten(path))
                {
                    if (attempt < 40) RetryLater(path, attempt + 1);
                    return;
                }
                var candidate = new Candidate(path, file.Length, file.LastWriteTimeUtc, FileIdentity.Of(path), marks);
                _owner._ui.Post(_ => { if (_owner._session == this) _owner.Add(candidate); }, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Gone again already. */ }
        }

        /// <summary>On its own clock, so one slow download doesn't hold up the queue.</summary>
        private void RetryLater(string path, int attempt)
        {
            var delay = TimeSpan.FromSeconds(Math.Min(30, 1 + attempt));
            _ = Task.Delay(delay, _stop.Token).ContinueWith(
                _ => Enqueue(path, attempt, TimeSpan.Zero), _stop.Token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }

        private static bool IsBeingWritten(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                return false;
            }
            catch (IOException) { return true; }
        }

        public void Dispose()
        {
            _stop.Cancel();
            foreach (var watcher in _watchers) watcher.Dispose();
        }
    }

    // MARK: - Saving

    private void Save()
    {
        try { FileStorage.WriteAtomically(_path, JsonSerializer.SerializeToUtf8Bytes(_records, CacheJson.Default.ListDownloadRecord)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Cache: the downloads list was not saved — {e.Message}");
        }
    }

    private static List<DownloadRecord> Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllBytes(path), CacheJson.Default.ListDownloadRecord) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }
}
