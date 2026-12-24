namespace Cache.Core;

/// <summary>
/// Turns what happens on the PC into clips: a copy, a screenshot, something
/// dropped on the panel. Lives on the UI thread; the slow parts don't.
/// </summary>
public sealed class CaptureService
{
    private readonly ClipStore _store;
    private readonly AppSettings _settings;
    private readonly OcrService _ocr;

    /// <summary>One picture at a time, so the two halves of a screenshot can't both arrive first.</summary>
    private readonly SemaphoreSlim _onePicture = new(1, 1);

    public CaptureService(ClipStore store, AppSettings settings, OcrService ocr)
    {
        _store = store;
        _settings = settings;
        _ocr = ocr;
    }

    /// <summary>The clipboard changed, and <paramref name="source"/> was in front when it did.</summary>
    public async Task FileClipboardAsync(SourceApp? source, bool hasOwner)
    {
        if (_settings.Current.IsPaused) return;
        if (source?.Path is { } path && _settings.Current.IgnoredApps.Exists(ignored => SourceAppFinder.IsSameApp(ignored, path))) return;

        var ignoredKinds = _settings.IgnoredKinds;
        var content = await Task.Run(() => ClipboardReader.Read(ignoredKinds));
        if (content is null || _settings.Current.IsPaused) return;

        if (content.Image is null)
        {
            if (!string.IsNullOrWhiteSpace(content.Text)) _store.InsertText(content.Text, content.Kind, source);
            return;
        }

        await _onePicture.WaitAsync();
        try
        {
            var stored = await Task.Run(() => ImageIngest.StoreClipboardAsync(content.Image, content.ImageIsPng));
            if (stored is null) return;

            // Win+PrtScn saves a file and copies it as well. The file is already here.
            if (await TwinOfAsync(stored, DateTimeOffset.UtcNow) is { } twin)
            {
                Discard(stored);
                // Or it is the same picture, copied again: back to the front.
                if (!twin.IsScreenshot) _store.BringToFront(twin);
                return;
            }
            // Print Screen copies on nobody's behalf.
            var isScreenshot = SourceAppFinder.IsScreenshotTool(source) || !hasOwner;
            if (isScreenshot && !_settings.Current.CapturesScreenshots)
            {
                Discard(stored);
                return;
            }
            Read(_store.InsertImage(stored, isScreenshot ? SourceApp.Screenshot : source, isScreenshot));
        }
        finally { _onePicture.Release(); }
    }

    public async Task FileScreenshotAsync(string path, DateTimeOffset takenAt)
    {
        if (!_settings.Current.CapturesScreenshots) return;
        // Paused means paused: what is taken now isn't picked up later either.
        RememberFiled(takenAt);
        if (_settings.Current.IsPaused) return;

        await _onePicture.WaitAsync();
        try
        {
            if (_store.Clips.Any(c => string.Equals(c.OriginalPath, path, StringComparison.OrdinalIgnoreCase) && (c.CreatedAt - takenAt).Duration() < TimeSpan.FromMinutes(2))) return;
            var stored = await Task.Run(() => ImageIngest.StoreFileAsync(path));
            if (stored is null) return;

            if (await TwinOfAsync(stored, takenAt) is { } twin)
            {
                Discard(stored);
                _store.MarkAsScreenshot(twin, path);
                return;
            }
            Read(_store.InsertImage(stored, SourceApp.Screenshot, isScreenshot: true, path, takenAt));
        }
        finally { _onePicture.Release(); }
    }

    public async Task FileDroppedFilesAsync(IReadOnlyList<string> paths)
    {
        var others = new List<string>();
        foreach (var path in paths)
        {
            var stored = FileTypes.IsImage(path) ? await Task.Run(() => ImageIngest.StoreFileAsync(path)) : null;
            if (stored is null) others.Add(path);
            else Read(_store.InsertImage(stored, SourceApp.Drop, isScreenshot: false, path));
        }
        if (others.Count > 0) _store.InsertText(string.Join('\n', others), ClipKind.File, SourceApp.Drop);
    }

    public void FileDroppedText(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) _store.InsertText(text, ClipKindDetector.Detect(text), SourceApp.Drop);
    }

    /// <summary>Pictures whose text was never read, because Cache was closed first.</summary>
    public void ReadOlderPictures()
    {
        foreach (var clip in _store.Clips.Where(c => c.Kind == ClipKind.Image && c.OcrText is null)) Read(clip);
    }

    private void Read(Clip clip)
    {
        if (FileStorage.PathOf(clip.ImageFilename) is { } path) _ocr.Enqueue(clip.Id, path);
    }

    private async Task<Clip?> TwinOfAsync(StoredImage stored, DateTimeOffset around)
    {
        foreach (var candidate in _store.PossibleTwins(stored.PixelWidth, stored.PixelHeight, around))
        {
            var (mine, theirs) = (FileStorage.PathOf(stored.ImageFilename)!, FileStorage.PathOf(candidate.ImageFilename)!);
            if (await Task.Run(() => ImageIngest.SamePictureAsync(mine, theirs))) return candidate;
        }
        return null;
    }

    private static void Discard(StoredImage stored)
    {
        FileStorage.Delete(FileStorage.PathOf(stored.ImageFilename));
        FileStorage.Delete(FileStorage.PathOf(stored.ThumbnailFilename));
    }

    private void RememberFiled(DateTimeOffset takenAt)
    {
        if (_settings.Current.LastScreenshotFiledAt >= takenAt) return;
        _settings.Update(nameof(SettingsData.LastScreenshotFiledAt), s => s.LastScreenshotFiledAt = takenAt);
    }
}
