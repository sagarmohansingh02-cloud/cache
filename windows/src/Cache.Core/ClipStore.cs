using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Cache.Core;

/// <summary>
/// The history. Every read and write goes through here, on one thread — the UI
/// thread in the app. The list is kept in memory, newest first, with long texts
/// cut to their head, so search and scrolling never touch the disk.
/// </summary>
public sealed class ClipStore : IDisposable
{
    private const int Corrupt = 11, NotADatabase = 26;

    private SqliteConnection _database;
    private readonly AppSettings _settings;
    private readonly List<Clip> _clips = [];

    public IReadOnlyList<Clip> Clips => _clips;

    /// <summary>Something in the list changed.</summary>
    public event Action? Changed;

    /// <summary>Something new landed, or copying it again brought an old clip back to the front.</summary>
    public event Action<Clip>? Captured;

    public ClipStore(AppSettings settings, string? path = null)
    {
        _settings = settings;
        path ??= FileStorage.Database;
        try
        {
            _database = Connect(path);
            Load();
        }
        // Only a damaged file. A full disk, or a file another program holds, leaves a good history where it is.
        catch (SqliteException e) when (e.SqliteErrorCode is Corrupt or NotADatabase)
        {
            System.Diagnostics.Trace.TraceError($"Cache: the history could not be read ({e.Message}); setting it aside");
            _database?.Dispose();
            _clips.Clear();
            SetAside(path);
            _database = Connect(path);
        }
    }

    // MARK: - Opening

    /// <summary>A store that won't open is set aside, never deleted, and a new one takes its place.</summary>
    private static void SetAside(string path)
    {
        var stamp = DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture);
        foreach (var suffix in new[] { string.Empty, "-shm", "-wal" })
        {
            if (File.Exists(path + suffix)) File.Move(path + suffix, $"{path}.unreadable-{stamp}{suffix}");
        }
    }

    private static SqliteConnection Connect(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA secure_delete = ON;
                CREATE TABLE IF NOT EXISTS clips (
                    id TEXT PRIMARY KEY,
                    createdAt TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    text TEXT,
                    imageFilename TEXT,
                    thumbnailFilename TEXT,
                    ocrText TEXT,
                    sourceAppName TEXT,
                    sourceAppPath TEXT,
                    isPinned INTEGER NOT NULL DEFAULT 0,
                    category TEXT,
                    pixelWidth INTEGER,
                    pixelHeight INTEGER,
                    byteSize INTEGER,
                    originalPath TEXT,
                    isScreenshot INTEGER NOT NULL DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS clips_createdAt ON clips (createdAt DESC);
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void Load()
    {
        using var command = _database.CreateCommand();
        command.CommandText = $"""
            SELECT id, createdAt, kind,
                   CASE WHEN kind = 'file' THEN text ELSE substr(text, 1, {Clip.HeadLength}) END,
                   length(text), imageFilename, thumbnailFilename, ocrText, sourceAppName, sourceAppPath,
                   isPinned, category, pixelWidth, pixelHeight, byteSize, originalPath, isScreenshot
            FROM clips ORDER BY createdAt DESC
            """;
        using var row = command.ExecuteReader();
        string? Text(int i) => row.IsDBNull(i) ? null : row.GetString(i);
        int? Number(int i) => row.IsDBNull(i) ? null : row.GetInt32(i);

        while (row.Read())
        {
            if (!Guid.TryParse(row.GetString(0), out var id)
                || !DateTimeOffset.TryParse(row.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var created)) continue;
            var text = Text(3);
            _clips.Add(new Clip
            {
                Id = id,
                CreatedAt = created,
                Kind = ClipKindExtensions.FromStorageValue(row.GetString(2)),
                Text = text,
                // SQLite counts whole characters and .NET counts UTF-16 units,
                // so this is only trusted to say "there is more than the head".
                TextLength = text is null ? 0 : (Number(4) ?? 0) > Clip.HeadLength ? int.MaxValue : text.Length,
                ImageFilename = Text(5),
                ThumbnailFilename = Text(6),
                OcrText = Text(7),
                SourceAppName = Text(8),
                SourceAppPath = Text(9),
                IsPinned = row.GetInt32(10) != 0,
                Category = Text(11),
                PixelWidth = Number(12),
                PixelHeight = Number(13),
                ByteSize = row.IsDBNull(14) ? null : row.GetInt64(14),
                OriginalPath = Text(15),
                IsScreenshot = row.GetInt32(16) != 0,
            });
        }
    }

    // MARK: - Inserting

    /// <summary>
    /// Text, links, code, colours and file paths. Copying something already in
    /// the history brings that clip back to the front instead of adding a
    /// duplicate, so the history stays a list of distinct things.
    /// </summary>
    public Clip InsertText(string text, ClipKind kind, SourceApp? source)
    {
        if (Existing(text, kind) is { } existing)
        {
            if (source is not null) (existing.SourceAppName, existing.SourceAppPath) = (source.Name, source.Path);
            BringToFront(existing);
            return existing;
        }

        var isLong = kind != ClipKind.File && text.Length > Clip.HeadLength;
        var clip = new Clip
        {
            Id = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow,
            Kind = kind,
            Text = isLong ? text[..Clip.HeadLength] : text,
            TextLength = text.Length,
            SourceAppName = source?.Name,
            SourceAppPath = source?.Path,
        };
        Insert(clip, text);
        return clip;
    }

    /// <summary>An image whose files are already written.</summary>
    public Clip InsertImage(StoredImage stored, SourceApp? source, bool isScreenshot, string? originalPath = null, DateTimeOffset? takenAt = null)
    {
        var clip = new Clip
        {
            Id = Guid.NewGuid(),
            CreatedAt = takenAt ?? DateTimeOffset.UtcNow,
            Kind = ClipKind.Image,
            ImageFilename = stored.ImageFilename,
            ThumbnailFilename = stored.ThumbnailFilename,
            PixelWidth = stored.PixelWidth,
            PixelHeight = stored.PixelHeight,
            ByteSize = stored.ByteSize,
            SourceAppName = source?.Name,
            SourceAppPath = source?.Path,
            IsScreenshot = isScreenshot,
            OriginalPath = originalPath,
        };
        Insert(clip, null);
        return clip;
    }

    /// <summary>Copied again: the same clip, new again.</summary>
    public void BringToFront(Clip clip)
    {
        clip.CreatedAt = DateTimeOffset.UtcNow;
        Execute(
            "UPDATE clips SET createdAt = $date, sourceAppName = $name, sourceAppPath = $path WHERE id = $id",
            ("$date", Stamp(clip.CreatedAt)), ("$name", clip.SourceAppName), ("$path", clip.SourceAppPath), ("$id", Key(clip.Id)));
        _clips.Remove(clip);
        _clips.Insert(0, clip);
        Changed?.Invoke();
        Captured?.Invoke(clip);
    }

    private void Insert(Clip clip, string? fullText)
    {
        Execute(
            """
            INSERT INTO clips (id, createdAt, kind, text, imageFilename, thumbnailFilename, sourceAppName, sourceAppPath,
                               pixelWidth, pixelHeight, byteSize, originalPath, isScreenshot)
            VALUES ($id, $date, $kind, $text, $image, $thumb, $name, $path, $width, $height, $bytes, $original, $shot)
            """,
            ("$id", Key(clip.Id)), ("$date", Stamp(clip.CreatedAt)), ("$kind", clip.Kind.ToStorageValue()), ("$text", fullText),
            ("$image", clip.ImageFilename), ("$thumb", clip.ThumbnailFilename), ("$name", clip.SourceAppName), ("$path", clip.SourceAppPath),
            ("$width", clip.PixelWidth), ("$height", clip.PixelHeight), ("$bytes", clip.ByteSize), ("$original", clip.OriginalPath),
            ("$shot", clip.IsScreenshot ? 1 : 0));

        // Almost always the front. A screenshot picked up later goes where its moment was.
        var position = _clips.FindIndex(c => c.CreatedAt <= clip.CreatedAt);
        _clips.Insert(position < 0 ? _clips.Count : position, clip);
        Prune();
        Changed?.Invoke();
        Captured?.Invoke(clip);
    }

    private Clip? Existing(string text, ClipKind kind)
    {
        var head = kind != ClipKind.File && text.Length > Clip.HeadLength ? text[..Clip.HeadLength] : text;
        return _clips.Find(c => c.Kind == kind && c.Text == head
            && (head.Length == text.Length ? !c.IsTruncated : FullText(c) == text));
    }

    // MARK: - Reading

    /// <summary>The whole text, read back from disk when only the head is in memory.</summary>
    public string FullText(Clip clip)
    {
        if (!clip.IsTruncated) return clip.Text ?? string.Empty;
        using var command = _database.CreateCommand();
        command.CommandText = "SELECT text FROM clips WHERE id = $id";
        command.Parameters.AddWithValue("$id", Key(clip.Id));
        return command.ExecuteScalar() as string ?? clip.Text ?? string.Empty;
    }

    public Clip? Find(Guid id) => _clips.Find(c => c.Id == id);

    /// <summary>
    /// A picture of the same size filed in the last couple of minutes — the
    /// other half of a screenshot Windows both copied and saved, perhaps.
    /// </summary>
    public IReadOnlyList<Clip> PossibleTwins(int width, int height, DateTimeOffset around) =>
        [.. _clips.Where(c => c.Kind == ClipKind.Image && c.PixelWidth == width && c.PixelHeight == height
            && (c.CreatedAt - around).Duration() < TimeSpan.FromMinutes(2)).Take(4)];

    public int UnstarredCount => _clips.Count(c => !c.IsPinned);

    /// <summary>Apps clips have come from lately, offered when choosing apps to ignore.</summary>
    public IReadOnlyList<SourceApp> RecentSources() =>
        [.. _clips.Where(c => c.SourceAppPath is not null)
            .DistinctBy(c => c.SourceAppPath, StringComparer.OrdinalIgnoreCase)
            .Select(c => new SourceApp(c.SourceAppName, c.SourceAppPath))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];

    // MARK: - Changing

    public void ToggleStar(Clip clip)
    {
        clip.IsPinned = !clip.IsPinned;
        Execute("UPDATE clips SET isPinned = $on WHERE id = $id", ("$on", clip.IsPinned ? 1 : 0), ("$id", Key(clip.Id)));
        Changed?.Invoke();
    }

    /// <summary>File a clip into a collection, or pass null to take it out.</summary>
    public void SetCollection(Clip clip, string? name)
    {
        clip.Category = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        Execute("UPDATE clips SET category = $name WHERE id = $id", ("$name", clip.Category), ("$id", Key(clip.Id)));
        Changed?.Invoke();
    }

    /// <summary>Only the label goes; its clips stay in the history.</summary>
    public void RemoveCollection(string name)
    {
        foreach (var clip in _clips.Where(c => c.Category == name)) clip.Category = null;
        Execute("UPDATE clips SET category = NULL WHERE category = $name", ("$name", name));
        Changed?.Invoke();
    }

    /// <summary>The clip may have been deleted while its text was being read; that is fine.</summary>
    public void SetOcrText(Guid id, string text)
    {
        if (Find(id) is not { } clip) return;
        clip.OcrText = text;
        Execute("UPDATE clips SET ocrText = $text WHERE id = $id", ("$text", text), ("$id", Key(id)));
        Changed?.Invoke();
    }

    /// <summary>The copied half of a screenshot learns where the saved half is.</summary>
    public void MarkAsScreenshot(Clip clip, string? originalPath)
    {
        clip.IsScreenshot = true;
        clip.OriginalPath = originalPath ?? clip.OriginalPath;
        Execute(
            "UPDATE clips SET isScreenshot = 1, originalPath = $path WHERE id = $id",
            ("$path", clip.OriginalPath), ("$id", Key(clip.Id)));
        Changed?.Invoke();
    }

    // MARK: - Removing

    /// <summary>For good, files included.</summary>
    public void Delete(IEnumerable<Guid> ids)
    {
        var doomed = ids.Select(Find).OfType<Clip>().ToList();
        if (doomed.Count == 0) return;
        Remove(doomed);
        ForgetWhatWasDeleted();
        Changed?.Invoke();
    }

    /// <summary>Every unstarred clip. Starring is the user saying "keep this", and a bulk clear doesn't override it.</summary>
    public int ClearHistory()
    {
        var doomed = _clips.Where(c => !c.IsPinned).ToList();
        Remove(doomed);
        ForgetWhatWasDeleted();
        Changed?.Invoke();
        return doomed.Count;
    }

    /// <summary>
    /// Deleted text would stay readable in the write-ahead log for days. Not
    /// done when the history limit removes a clip: that can be on every copy.
    /// </summary>
    private void ForgetWhatWasDeleted() => Execute("PRAGMA wal_checkpoint(TRUNCATE)");

    /// <summary>Applies a history limit that was just lowered.</summary>
    public void ApplyHistoryLimit()
    {
        Prune();
        Changed?.Invoke();
    }

    private void Prune()
    {
        var overflow = UnstarredCount - Math.Min(_settings.Current.HistoryLimit, AppSettings.MaxHistoryLimit);
        if (overflow <= 0) return;
        Remove([.. Enumerable.Reverse(_clips).Where(c => !c.IsPinned).Take(overflow)]);
    }

    private void Remove(List<Clip> doomed)
    {
        using (var transaction = _database.BeginTransaction())
        {
            foreach (var clip in doomed) Execute("DELETE FROM clips WHERE id = $id", ("$id", Key(clip.Id)));
            transaction.Commit();
        }
        var gone = doomed.ToHashSet();
        _clips.RemoveAll(gone.Contains);
        foreach (var clip in doomed) FileStorage.DeleteFiles(clip);
    }

    public void SweepOrphans() => FileStorage.SweepOrphans(
        _clips.SelectMany(c => new[] { c.ImageFilename, c.ThumbnailFilename }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase));

    // MARK: - Plumbing

    private static string Key(Guid id) => id.ToString("D");

    /// <summary>UTC and fixed-width, so sorting the text sorts the dates.</summary>
    private static string Stamp(DateTimeOffset date) => date.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private void Execute(string sql, params (string Name, object? Value)[] values)
    {
        using var command = _database.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public void Dispose() => _database.Dispose();
}
