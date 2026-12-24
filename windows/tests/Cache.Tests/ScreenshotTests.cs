using Cache.Core;
using Xunit;

namespace Cache.Tests;

/// <summary>Watching a real folder for screenshots.</summary>
public sealed class ScreenshotTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly AppSettings _settings;

    public ScreenshotTests() => _settings = new AppSettings(_folder["Settings.json"]);

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Switching_back_on_leaves_out_what_was_taken_while_it_was_off()
    {
        var folder = Directory.CreateDirectory(_folder["Screenshots"]).FullName;
        _settings.Update(nameof(SettingsData.ScreenshotFolder), s => { s.ScreenshotFolder = folder; s.LastScreenshotFiledAt = DateTimeOffset.UtcNow.AddHours(-1); });
        using var watcher = new ScreenshotWatcher(_settings);
        var found = new System.Collections.Concurrent.ConcurrentBag<string>();
        watcher.Found += (path, _) => found.Add(path);

        _settings.Update(nameof(SettingsData.CapturesScreenshots), s => s.SwitchScreenshots(false));
        watcher.Sync();
        File.Copy(TestFolder.Fixture("receipt.png"), Path.Combine(folder, "private.png"));
        await Task.Delay(700);
        _settings.Update(nameof(SettingsData.CapturesScreenshots), s => s.SwitchScreenshots(true));
        watcher.Sync();

        File.Copy(TestFolder.Fixture("receipt.png"), Path.Combine(folder, "wanted.png"));
        Assert.True(await TestFolder.Eventually(() => found.Any(p => p.EndsWith("wanted.png", StringComparison.Ordinal))), "the new screenshot was missed");
        Assert.DoesNotContain(found, p => p.EndsWith("private.png", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Notices_a_new_screenshot_even_when_its_folder_is_new_too()
    {
        var folder = _folder["Screenshots"];
        _settings.Update(nameof(SettingsData.ScreenshotFolder), s => s.ScreenshotFolder = folder);
        using var watcher = new ScreenshotWatcher(_settings);
        var found = new System.Collections.Concurrent.ConcurrentBag<string>();
        watcher.Found += (path, _) => found.Add(path);
        watcher.Sync();
        Assert.Equal(ScreenshotWatcher.Status.FolderMissing, watcher.Current);

        Directory.CreateDirectory(folder);
        File.Copy(TestFolder.Fixture("receipt.png"), Path.Combine(folder, "one.png"));
        Assert.True(await TestFolder.Eventually(() => found.Any(p => p.EndsWith("one.png", StringComparison.Ordinal))), "the first screenshot was missed");
        Assert.True(await TestFolder.Eventually(() => watcher.Current == ScreenshotWatcher.Status.Watching));

        File.Copy(TestFolder.Fixture("receipt.png"), Path.Combine(folder, "two.png"));
        Assert.True(await TestFolder.Eventually(() => found.Any(p => p.EndsWith("two.png", StringComparison.Ordinal))), "the second screenshot was missed");
    }
}
