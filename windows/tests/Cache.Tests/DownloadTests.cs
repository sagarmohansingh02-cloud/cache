using Cache.Core;
using Xunit;

namespace Cache.Tests;

/// <summary>Watching real folders, with the mark Windows writes on a real file.</summary>
public sealed class DownloadTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly AppSettings _settings;

    public DownloadTests() => _settings = new AppSettings(_folder["Settings.json"]);

    public void Dispose() => _folder.Dispose();

    private const string Mark = "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://www.example.com/files\r\nHostUrl=https://example.com/report.pdf\r\n";

    private DownloadsWatcher WatchTestFolders(out string downloads, out string elsewhere)
    {
        downloads = Directory.CreateDirectory(_folder["Downloads"]).FullName;
        elsewhere = Directory.CreateDirectory(_folder["Projects"]).FullName;
        var watcher = new DownloadsWatcher(_settings, _folder["Downloads.json"]) { PlacesForTests = (downloads, [_folder.Path]) };
        watcher.Sync();
        return watcher;
    }

    [Fact]
    public async Task Finds_a_marked_download_in_any_folder_and_follows_it()
    {
        using var watcher = WatchTestFolders(out var downloads, out var elsewhere);
        await Task.Delay(300);

        // The way a browser does it: a temporary name, the mark, then the real name.
        var partial = Path.Combine(elsewhere, "report.pdf.crdownload");
        File.WriteAllText(partial, "a report");
        File.WriteAllText(partial + ":Zone.Identifier", Mark);
        File.Move(partial, Path.Combine(elsewhere, "report.pdf"));
        // An ordinary file saved beside it is nobody's download.
        File.WriteAllText(Path.Combine(elsewhere, "notes.txt"), "mine");

        Assert.True(await TestFolder.Eventually(() => watcher.Records.Count == 1), "the download was missed");
        await Task.Delay(1_500);
        var record = Assert.Single(watcher.Records);
        Assert.Equal(("report.pdf", "example.com", "Projects"), (record.Name, record.Site, record.FolderName));

        // Moved and renamed: the same card, in its new place.
        Directory.CreateDirectory(_folder["Archive"]);
        File.Move(record.Path, _folder[@"Archive\final.pdf"]);
        Assert.True(await TestFolder.Eventually(() => watcher.Records is [{ Name: "final.pdf" }]), "the move was not followed");
        Assert.Equal(record.Id, watcher.Records[0].Id);

        File.Delete(_folder[@"Archive\final.pdf"]);
        Assert.True(await TestFolder.Eventually(() => watcher.Records.Count == 0), "the deleted file is still on the shelf");
    }

    [Fact]
    public async Task Anything_new_in_Downloads_counts_and_a_removed_card_stays_gone()
    {
        using var watcher = WatchTestFolders(out var downloads, out _);
        await Task.Delay(300);
        var arrived = 0;
        watcher.Arrived += _ => arrived++;
        var path = Path.Combine(downloads, "video.mp4");
        File.WriteAllText(path, "frames");
        // Announced just after it is added, on whichever thread stands in for the UI here.
        Assert.True(await TestFolder.Eventually(() => arrived == 1), "the arrival was not announced");
        Assert.Single(watcher.Records);

        watcher.Forget([watcher.Records[0].Id]);
        Assert.True(File.Exists(path), "taking a card off the shelf must never touch the file");
        File.Move(path, Path.Combine(downloads, "renamed.mp4"));
        await Task.Delay(2_000);
        Assert.Empty(watcher.Records);
    }

    [Fact]
    public async Task A_copy_of_a_download_is_not_a_second_download()
    {
        using var watcher = WatchTestFolders(out var downloads, out var elsewhere);
        await Task.Delay(300);
        var path = Path.Combine(downloads, "photo.jpg");
        File.WriteAllText(path, "pixels");
        File.WriteAllText(path + ":Zone.Identifier", Mark);
        Assert.True(await TestFolder.Eventually(() => watcher.Records.Count == 1));

        File.Copy(path, Path.Combine(elsewhere, "photo.jpg"));
        Assert.True(DownloadMarks.Read(Path.Combine(elsewhere, "photo.jpg")).IsDownload, "Windows copies the mark with the file");
        await Task.Delay(2_000);
        Assert.Single(watcher.Records);
    }

    [Fact]
    public async Task Waits_for_a_file_that_is_still_being_written()
    {
        using var watcher = WatchTestFolders(out var downloads, out _);
        await Task.Delay(300);
        using (var writing = new FileStream(Path.Combine(downloads, "big.iso"), FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            writing.Write("half"u8);
            writing.Flush();
            await Task.Delay(1_500);
            Assert.Empty(watcher.Records);
            writing.Write(" and the rest"u8);
        }
        Assert.True(await TestFolder.Eventually(() => watcher.Records.Count == 1, 15));
        Assert.Equal(17, watcher.Records[0].ByteSize);
    }
}
