using Cache.Core;
using Xunit;

namespace Cache.Tests;

public sealed class StoreTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly AppSettings _settings;

    public StoreTests() => _settings = new AppSettings(_folder["Settings.json"]);

    private ClipStore Open() => new(_settings, _folder["Cache.db"]);

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Keeps_clips_across_a_restart()
    {
        var app = new SourceApp("Notepad", @"C:\Windows\notepad.exe");
        using (var store = Open())
        {
            store.InsertText("first", ClipKind.Text, app);
            store.InsertText("https://example.com", ClipKind.Link, null);
            store.ToggleStar(store.Clips[1]);
            store.SetCollection(store.Clips[1], "Work");
        }
        using var again = Open();
        Assert.Equal(["https://example.com", "first"], again.Clips.Select(c => c.Text!));
        var clip = again.Clips[1];
        Assert.True(clip.IsPinned);
        Assert.Equal(("Work", "Notepad", app.Path), (clip.Category, clip.SourceAppName, clip.SourceAppPath));
        Assert.Equal(ClipKind.Link, again.Clips[0].Kind);
    }

    [Fact]
    public void Copying_again_moves_a_clip_to_the_front()
    {
        using var store = Open();
        store.InsertText("a", ClipKind.Text, null);
        store.InsertText("b", ClipKind.Text, null);
        var captured = 0;
        store.Captured += _ => captured++;
        store.InsertText("a", ClipKind.Text, null);
        Assert.Equal(["a", "b"], store.Clips.Select(c => c.Text!));
        Assert.Equal(1, captured);
    }

    [Fact]
    public void A_long_text_keeps_its_head_in_memory_and_the_rest_on_disk()
    {
        var text = new string('x', Clip.HeadLength) + "é — the end";
        using (var store = Open())
        {
            var clip = store.InsertText(text, ClipKind.Text, null);
            Assert.Equal(Clip.HeadLength, clip.Text!.Length);
            Assert.Equal(text, store.FullText(clip));
            store.InsertText(text + "!", ClipKind.Text, null);
            store.InsertText(text, ClipKind.Text, null);
            Assert.Equal(2, store.Clips.Count);
        }
        using var again = Open();
        Assert.Equal(text, again.FullText(again.Clips[0]));
        again.InsertText(text, ClipKind.Text, null);
        Assert.Equal(2, again.Clips.Count);
    }

    [Fact]
    public void The_limit_and_clearing_spare_starred_clips()
    {
        _settings.Update(nameof(SettingsData.HistoryLimit), s => s.HistoryLimit = 3);
        using var store = Open();
        var starred = store.InsertText("keep me", ClipKind.Text, null);
        store.ToggleStar(starred);
        for (var i = 0; i < 6; i++) store.InsertText($"clip {i}", ClipKind.Text, null);

        Assert.Equal(["clip 5", "clip 4", "clip 3", "keep me"], store.Clips.Select(c => c.Text!));
        Assert.Equal(3, store.ClearHistory());
        Assert.Equal("keep me", Assert.Single(store.Clips).Text);
    }

    [Fact]
    public void Cleared_text_is_gone_from_the_files()
    {
        const string secret = "a-very-particular-sentence-4471";
        using (var store = Open())
        {
            store.InsertText(secret, ClipKind.Text, null);
            store.ClearHistory();
        }
        foreach (var file in Directory.EnumerateFiles(_folder.Path, "Cache.db*"))
        {
            Assert.DoesNotContain(secret, System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file)), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Deleted_text_is_gone_while_cache_is_still_running()
    {
        const string secret = "another-particular-sentence-4471";
        using var store = Open();
        var clip = store.InsertText(secret, ClipKind.Text, null);
        store.InsertText("something else", ClipKind.Text, null);
        store.Delete([clip.Id]);
        // Not Cache.db-shm: it is only an index of page numbers, and locked while it is in use.
        foreach (var file in Directory.EnumerateFiles(_folder.Path, "Cache.db*").Where(f => !f.EndsWith("-shm", StringComparison.Ordinal)))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var contents = new MemoryStream();
            stream.CopyTo(contents);
            Assert.DoesNotContain(secret, System.Text.Encoding.Latin1.GetString(contents.ToArray()), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_history_that_is_only_out_of_reach_stays_where_it_is()
    {
        using (var store = Open()) store.InsertText("keep me", ClipKind.Text, null);
        using (new FileStream(_folder["Cache.db"], FileMode.Open, FileAccess.ReadWrite, FileShare.Delete)) // It could still be moved.
        {
            Assert.ThrowsAny<Exception>(() => Open().Dispose());
        }
        Assert.Empty(Directory.EnumerateFiles(_folder.Path, "Cache.db.unreadable-*"));
        using var again = Open();
        Assert.Equal("keep me", Assert.Single(again.Clips).Text);
    }

    [Fact]
    public void A_history_set_aside_keeps_its_pictures()
    {
        string Picture(string name, int daysOld)
        {
            var path = Path.Combine(FileStorage.Clips, name);
            File.WriteAllText(path, "a picture");
            File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
            return path;
        }
        string picture = Picture("belongs-to-the-old-history.png", 3), orphan = Picture("left-behind-since.png", 1);
        var aside = FileStorage.Database + ".unreadable-2026-12-24-000000";
        File.WriteAllText(aside, "the old history");
        File.SetLastWriteTimeUtc(aside, DateTime.UtcNow.AddDays(-2));
        try
        {
            FileStorage.SweepOrphans(new HashSet<string>());
            Assert.True(File.Exists(picture), "the set-aside history lost a picture");
            Assert.False(File.Exists(orphan), "a picture nothing refers to was kept");
        }
        finally { File.Delete(aside); }
        FileStorage.SweepOrphans(new HashSet<string>());
        Assert.False(File.Exists(picture), "a picture nothing refers to was kept");
    }

    [Fact]
    public void A_damaged_history_is_set_aside_not_lost()
    {
        File.WriteAllText(_folder["Cache.db"], new string('?', 5_000));
        using var store = Open();
        store.InsertText("still works", ClipKind.Text, null);
        Assert.Single(store.Clips);
        Assert.Single(Directory.EnumerateFiles(_folder.Path, "Cache.db.unreadable-*"));
    }

    [Fact]
    public void A_history_damaged_in_the_middle_is_set_aside_too()
    {
        using (var store = Open())
        {
            for (var i = 0; i < 200; i++) store.InsertText($"clip {i} " + new string('x', 400), ClipKind.Text, null);
        }
        // The header survives, so it opens; the pages behind it don't.
        using (var file = File.OpenWrite(_folder["Cache.db"]))
        {
            file.Position = 4_096;
            file.Write(Enumerable.Repeat((byte)0xEE, (int)file.Length - 4_096).ToArray());
        }
        using var again = Open();
        Assert.Empty(again.Clips);
        again.InsertText("still works", ClipKind.Text, null);
        Assert.NotEmpty(Directory.EnumerateFiles(_folder.Path, "Cache.db.unreadable-*"));
    }

    [Fact]
    public void Counts_and_filters_in_one_pass()
    {
        using var store = Open();
        store.InsertText("coffee", ClipKind.Text, null);
        store.InsertText("#fff", ClipKind.Color, null);
        store.InsertText("tea", ClipKind.Text, null);
        store.SetCollection(store.Clips[0], "Drinks");

        var index = new ClipIndex(store.Clips, new ClipFilter.OfKind(ClipKind.Text), starredOnly: false, " COFF ");
        Assert.Equal("coffee", Assert.Single(index.Visible).Text);
        Assert.Equal((3, 2, 1), (index.Total, index.Count(new ClipFilter.OfKind(ClipKind.Text)), index.Count(new ClipFilter.InCollection("Drinks"))));

        store.RemoveCollection("Drinks");
        Assert.Equal(3, store.Clips.Count);
        Assert.All(store.Clips, c => Assert.Null(c.Category));
    }

    [Fact]
    public void Settings_survive_a_restart_and_a_damaged_file()
    {
        _settings.Update(nameof(SettingsData.Collections), s => s.Collections.Add("Assets"));
        Assert.Equal("Assets", Assert.Single(new AppSettings(_folder["Settings.json"]).Current.Collections));

        File.WriteAllText(_folder["Settings.json"], "{ not json");
        Assert.True(new AppSettings(_folder["Settings.json"]).Current.ShowsDownloads);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0\0\0")] // What a power cut can leave behind.
    public void Damaged_settings_capture_nothing_and_remove_nothing(string contents)
    {
        File.WriteAllText(_folder["Settings.json"], contents);
        var settings = new AppSettings(_folder["Settings.json"]).Current;
        Assert.True(settings.IsPaused);
        Assert.Equal(AppSettings.MaxHistoryLimit, settings.HistoryLimit);
        Assert.Equal(contents, File.ReadAllText(Assert.Single(Directory.EnumerateFiles(_folder.Path, "Settings.json.unreadable-*"))));
    }

    [Fact]
    public async Task Settings_another_program_is_reading_are_waited_for()
    {
        _settings.Update(nameof(SettingsData.IgnoredApps), s => s.IgnoredApps.Add(@"C:\bank.exe"));
        var held = new FileStream(_folder["Settings.json"], FileMode.Open, FileAccess.Read, FileShare.None);
        var letGo = Task.Run(async () => { await Task.Delay(150); held.Dispose(); });
        var settings = new AppSettings(_folder["Settings.json"]).Current;
        await letGo;
        Assert.False(settings.IsPaused);
        Assert.Single(settings.IgnoredApps);
    }

    [Fact]
    public void Settings_that_stay_locked_are_never_written_over()
    {
        _settings.Update(nameof(SettingsData.IgnoredApps), s => s.IgnoredApps.Add(@"C:\bank.exe"));
        using (new FileStream(_folder["Settings.json"], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => new AppSettings(_folder["Settings.json"]));
        }
        Assert.Single(new AppSettings(_folder["Settings.json"]).Current.IgnoredApps);
    }

    [Fact]
    public void Settings_from_before_the_dot_show_it()
    {
        File.WriteAllText(_folder["Settings.json"], """{ "HasOpenedBefore": true, "OpensAtTopEdge": false, "HistoryLimit": 500 }""");
        var settings = new AppSettings(_folder["Settings.json"]).Current;
        Assert.True(settings.ShowsDot);
        Assert.Equal(500, settings.HistoryLimit);
    }

    [Fact]
    public void A_first_start_is_not_paused() => Assert.False(new AppSettings(_folder["Nothing here.json"]).Current.IsPaused);
}
