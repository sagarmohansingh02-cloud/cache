using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cache.Core;

/// <summary>Everything the user can choose, as it is saved.</summary>
public sealed class SettingsData
{
    public bool IsPaused { get; set; }
    public int HistoryLimit { get; set; } = 1_000;
    public bool CapturesScreenshots { get; set; } = true;
    public string? ScreenshotFolder { get; set; }
    public DateTimeOffset? LastScreenshotFiledAt { get; set; }
    public List<string> IgnoredApps { get; set; } = [];
    public List<string> IgnoredKinds { get; set; } = [];
    public List<string> Collections { get; set; } = [];
    public string Shortcut { get; set; } = Shortcuts.Default;
    public bool ShowsDot { get; set; } = true;
    public bool ShowsCopyPeek { get; set; } = true;
    public bool ShowsDownloads { get; set; } = true;
    public bool ShowsDownloadPeek { get; set; } = true;
    public List<string> DownloadFolders { get; set; } = [];
    public bool HasOpenedBefore { get; set; }

    /// <summary>Switching back on starts from now: what was taken while it was off was deliberately not wanted.</summary>
    public void SwitchScreenshots(bool on)
    {
        CapturesScreenshots = on;
        if (on) LastScreenshotFiledAt = DateTimeOffset.UtcNow;
    }
}

/// <summary>The shortcuts Cache can be opened with, as "Ctrl+Shift+V".</summary>
public static class Shortcuts
{
    public const string Default = "Ctrl+Shift+V";

    /// <summary>
    /// A short list rather than a free recorder: these are the ones Windows
    /// leaves alone. Ctrl+Shift+V is also "paste as plain text" in some apps,
    /// which is why there are others.
    /// </summary>
    public static readonly IReadOnlyList<string> Choices = [Default, "Ctrl+Alt+V", "Alt+Shift+V", "Ctrl+Shift+C", "Ctrl+Alt+Space"];

    private const uint Alt = 1, Control = 2, Shift = 4;

    /// <summary>The modifiers and key code RegisterHotKey wants.</summary>
    public static (uint Modifiers, uint Key)? Parse(string shortcut)
    {
        uint modifiers = 0, key = 0;
        foreach (var part in shortcut.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part)
            {
                case "Ctrl": modifiers |= Control; break;
                case "Alt": modifiers |= Alt; break;
                case "Shift": modifiers |= Shift; break;
                case "Space": key = 0x20; break;
                default:
                    if (part.Length != 1 || !char.IsAsciiLetterOrDigit(part[0])) return null;
                    key = char.ToUpperInvariant(part[0]);
                    break;
            }
        }
        return modifiers == 0 || key == 0 ? null : (modifiers, key);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SettingsData))]
[JsonSerializable(typeof(List<DownloadRecord>))]
internal sealed partial class CacheJson : JsonSerializerContext;

/// <summary>Preferences, saved as a small JSON file the moment one changes.</summary>
public sealed class AppSettings
{
    public const int MaxHistoryLimit = 2_000;
    public static readonly IReadOnlyList<int> HistoryLimitOptions = [100, 500, 1_000, 2_000];

    private readonly string _path;

    public SettingsData Current { get; }

    /// <summary>Raised with the name of what changed.</summary>
    public event Action<string>? Changed;

    public AppSettings(string? path = null)
    {
        _path = path ?? FileStorage.Settings;
        Current = Load(_path);
        Current.HistoryLimit = Math.Clamp(Current.HistoryLimit, 1, MaxHistoryLimit);
        if (Shortcuts.Parse(Current.Shortcut) is null) Current.Shortcut = Shortcuts.Default;
    }

    /// <summary>Make a change and save it: <c>settings.Update(nameof(SettingsData.IsPaused), s => s.IsPaused = true)</c>.</summary>
    public void Update(string name, Action<SettingsData> change)
    {
        change(Current);
        Save();
        Changed?.Invoke(name);
    }

    public IReadOnlySet<ClipKind> IgnoredKinds =>
        Current.IgnoredKinds.Select(ClipKindExtensions.FromStorageValue).ToHashSet();

    private void Save()
    {
        try { FileStorage.WriteAtomically(_path, JsonSerializer.SerializeToUtf8Bytes(Current, CacheJson.Default.SettingsData)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Cache: settings were not saved — {e.Message}");
        }
    }

    private static SettingsData Load(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return new SettingsData();
                return JsonSerializer.Deserialize(File.ReadAllBytes(path), CacheJson.Default.SettingsData) ?? throw new JsonException("The file is empty.");
            }
            catch (IOException) when (attempt < 10) { Thread.Sleep(50); /* A backup or a virus scanner has it for a moment. */ }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                // Cache still starts, but the apps to ignore and the history's
                // size are unknown now. So nothing is captured until you say so,
                // and nothing is removed for being over a limit.
                System.Diagnostics.Trace.TraceError($"Cache: the settings could not be read ({e.Message}); starting paused");
                // Still held by another program, with no copy kept: the next change would write over good settings. Better not to start.
                if (!SetAside(path) && e is IOException) throw;
                return new SettingsData { IsPaused = true, HistoryLimit = MaxHistoryLimit };
            }
        }
    }

    private static bool SetAside(string path)
    {
        try
        {
            File.Copy(path, $"{path}.unreadable-{DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}", overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
