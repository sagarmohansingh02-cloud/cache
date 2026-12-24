namespace Cache.Core;

/// <summary>
/// Where Cache keeps things: <c>%LOCALAPPDATA%\Cache</c>. The database holds
/// filenames only; the pictures live beside it in <c>Clips</c>.
/// </summary>
public static class FileStorage
{
    /// <summary>Lets the tests, and a second copy, keep a history of their own.</summary>
    public const string DataFolderVariable = "CACHE_DATA_DIR";

    public static string Root { get; } = Create(
        Environment.GetEnvironmentVariable(DataFolderVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cache"));

    public static string Clips { get; } = Create(Path.Combine(Root, "Clips"));

    public static string Database => Path.Combine(Root, "Cache.db");
    public static string Settings => Path.Combine(Root, "Settings.json");
    public static string Downloads => Path.Combine(Root, "Downloads.json");

    public static string? PathOf(string? filename) => string.IsNullOrEmpty(filename) ? null : Path.Combine(Clips, filename);

    private static string Create(string folder) => Directory.CreateDirectory(folder).FullName;

    public static void DeleteFiles(Clip clip)
    {
        Delete(PathOf(clip.ImageFilename));
        Delete(PathOf(clip.ThumbnailFilename));
    }

    public static void Delete(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Still open somewhere. The next launch sweeps it up. */ }
    }

    /// <summary>Pictures no clip refers to any more — left by a crash, or by a file that was open when its clip went.</summary>
    public static void SweepOrphans(IReadOnlySet<string> known)
    {
        // A history that was set aside still owns its pictures, all older than
        // itself. Without them it couldn't be brought back.
        var aside = new DirectoryInfo(Root).EnumerateFiles(Path.GetFileName(Database) + ".unreadable-*").Select(f => f.LastWriteTimeUtc).DefaultIfEmpty().Max();
        // An hour's grace: a picture being filed right now isn't in the database yet.
        var cutoff = DateTime.UtcNow.AddHours(-1);
        foreach (var file in new DirectoryInfo(Clips).EnumerateFiles())
        {
            if (!known.Contains(file.Name) && file.CreationTimeUtc < cutoff && file.CreationTimeUtc > aside) Delete(file.FullName);
        }
    }

    /// <summary>Written beside the old file and swapped in, so a crash never leaves half a file.</summary>
    public static void WriteAtomically(string path, byte[] contents)
    {
        var temporary = path + ".new";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(contents);
            // On the disk before the swap, or a power cut could leave an empty file in place of a good one.
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }
}
