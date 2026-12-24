using Cache.Core;
using Xunit;

namespace Cache.Tests;

public sealed class LogicTests
{
    [Theory]
    [InlineData("#fff", ClipKind.Color)]
    [InlineData("#4637E3", ClipKind.Color)]
    [InlineData("#4637E380", ClipKind.Color)]
    [InlineData("4637E3", ClipKind.Color)]
    [InlineData("rgb(70, 55, 227)", ClipKind.Color)]
    [InlineData("HSL(245, 75%, 55%)", ClipKind.Color)]
    [InlineData("447123", ClipKind.Text)] // A one-time code, not a colour.
    [InlineData("facade", ClipKind.Text)] // A word that happens to be hex.
    [InlineData("https://example.com/a?b=c", ClipKind.Link)]
    [InlineData("  https://example.com  ", ClipKind.Link)]
    [InlineData("https://example.com and more", ClipKind.Text)]
    [InlineData("mailto:someone@example.com", ClipKind.Text)]
    [InlineData("C:\\Users\\me", ClipKind.Text)]
    [InlineData("hello", ClipKind.Text)]
    [InlineData("First; second.", ClipKind.Text)]
    [InlineData("def go():\n    return 1", ClipKind.Code)]
    [InlineData("Dear all,\nsee you then", ClipKind.Text)]
    public void Detects_what_text_is(string text, ClipKind expected) => Assert.Equal(expected, ClipKindDetector.Detect(text));

    [Theory]
    [InlineData("#4637E3", "#4637E3", "rgb(70, 55, 227)", "hsl(245, 75%, 55%)", "cmyk(69%, 76%, 0%, 11%)")]
    [InlineData("rgb(255 0 0 / 50%)", "#FF0000", "rgb(255, 0, 0)", "hsl(0, 100%, 50%)", "cmyk(0%, 100%, 100%, 0%)")]
    [InlineData("hsl(120deg, 100%, 25%)", "#008000", "rgb(0, 128, 0)", "hsl(120, 100%, 25%)", "cmyk(100%, 0%, 100%, 50%)")]
    [InlineData("#000", "#000000", "rgb(0, 0, 0)", "hsl(0, 0%, 0%)", "cmyk(0%, 0%, 0%, 100%)")]
    public void Writes_a_colour_every_way(string text, params string[] expected) =>
        Assert.Equal(expected, ClipColor.Parse(text)!.Value.Notations().Select(n => n.Value));

    [Theory]
    [InlineData("rgb()")]
    [InlineData("#12")]
    [InlineData("rgb(a, b, c)")]
    [InlineData("")]
    [InlineData(null)]
    public void A_broken_colour_is_no_colour(string? text) => Assert.Null(ClipColor.Parse(text));

    [Fact]
    public void Knows_light_from_dark()
    {
        Assert.True(ClipColor.Parse("#ffffff")!.Value.IsLight);
        Assert.False(ClipColor.Parse("#4637E3")!.Value.IsLight);
    }

    [Theory]
    [InlineData(10, "Just now")]
    [InlineData(60, "1 min ago")]
    [InlineData(23 * 60, "23 min ago")]
    [InlineData(3 * 3600, "3 hr ago")]
    public void Says_how_long_ago(int seconds, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 23, 20, 0, 0, DateTimeOffset.Now.Offset);
        Assert.Equal(expected, RelativeTime.Format(now.AddSeconds(-seconds), now));
    }

    [Fact]
    public void Says_yesterday_and_days()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Local));
        Assert.Equal("Yesterday", RelativeTime.Format(now.AddHours(-26), now));
        Assert.Equal("3 days ago", RelativeTime.Format(now.AddDays(-3), now));
    }

    [Theory]
    [InlineData(1, "1 byte")]
    [InlineData(424, "424 bytes")]
    [InlineData(364 * 1024, "364 KB")]
    [InlineData(512L * 1024 * 1024, "512 MB")]
    public void Says_how_big(long bytes, string expected) => Assert.Equal(expected, ByteLabel.Format(bytes));

    [Fact]
    public void Search_ignores_case_and_accents()
    {
        Assert.True(TextSearch.Contains("Café Noir", "cafe"));
        Assert.True(TextSearch.Contains("RECEIPT 4471", "receipt"));
        Assert.False(TextSearch.Contains("tea", "coffee"));
    }

    [Theory]
    [InlineData("Ctrl+Shift+V", 6u, (uint)'V')]
    [InlineData("Ctrl+Alt+Space", 3u, 0x20u)]
    public void Reads_a_shortcut(string text, uint modifiers, uint key) => Assert.Equal((modifiers, key), Shortcuts.Parse(text));

    [Theory]
    [InlineData("V")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+F5x")]
    public void Refuses_a_shortcut_that_would_eat_a_key(string text) => Assert.Null(Shortcuts.Parse(text));

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe", true)] // Win+PrtScn
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.ScreenSketch\SnippingTool\SnippingTool.exe", true)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", false)]
    public void Knows_whose_pictures_are_screenshots(string path, bool expected) =>
        Assert.Equal(expected, SourceAppFinder.IsScreenshotTool(new SourceApp("x", path)));

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\8bitSolutionsLLC.bitwardendesktop_2026.10.1.0_x64__h4e712dmw3xyy\app\Bitwarden.exe",
        @"C:\Program Files\WindowsApps\8bitSolutionsLLC.bitwardendesktop_2026.12.0.0_x64__h4e712dmw3xyy\app\Bitwarden.exe", true)]
    [InlineData(@"C:\Users\me\AppData\Local\slack\app-4.41.98\slack.exe", @"c:\users\me\appdata\local\slack\app-4.42.0\slack.exe", true)]
    [InlineData(@"C:\Windows\notepad.exe", @"C:\WINDOWS\Notepad.exe", true)]
    [InlineData(@"C:\Program Files\WindowsApps\One.App_1.0.0.0_x64__aaaa\a.exe", @"C:\Program Files\WindowsApps\Two.App_1.0.0.0_x64__aaaa\a.exe", false)]
    [InlineData(@"C:\Program Files\WindowsApps\One.App_1.0.0.0_x64__aaaa\a.exe", @"C:\Program Files\WindowsApps\One.App_1.0.0.0_x64__bbbb\a.exe", false)]
    [InlineData(@"C:\Users\me\AppData\Local\slack\app-4.41.98\slack.exe", @"C:\Users\me\AppData\Local\discord\app-4.41.98\discord.exe", false)]
    public void Knows_an_app_after_it_updates(string before, string after, bool expected) =>
        Assert.Equal(expected, SourceAppFinder.IsSameApp(before, after));

    [Theory]
    [InlineData("setup.exe", DownloadKind.App)]
    [InlineData("invoice.pdf.vbs", DownloadKind.App)]
    [InlineData("run.JS", DownloadKind.App)]
    [InlineData("site.url", DownloadKind.App)]
    [InlineData("shortcut.lnk", DownloadKind.App)]
    [InlineData("tweak.reg", DownloadKind.App)]
    [InlineData("saver.scr", DownloadKind.App)]
    [InlineData("invoice.pdf", DownloadKind.Document)]
    [InlineData("photo.png", DownloadKind.Image)]
    [InlineData("font.ttf", DownloadKind.Other)]
    public void Knows_what_would_run(string name, DownloadKind expected) => Assert.Equal(expected, FileTypes.KindOf(name));

    [Fact]
    public void The_drive_windows_is_on_is_built_in() => Assert.False(ExternalDrive.Is(Path.GetPathRoot(Environment.SystemDirectory)!));

    [Fact]
    public void Every_offered_shortcut_is_readable() => Assert.All(Shortcuts.Choices, s => Assert.NotNull(Shortcuts.Parse(s)));

    [Fact]
    public void Reads_the_mark_of_a_download()
    {
        var marks = DownloadMarks.Parse("[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://www.example.com/page\r\nHostUrl=https://cdn.example.net/f.zip\r\n");
        Assert.True(marks.IsDownload);
        Assert.Equal("example.com", marks.Site);
    }

    [Theory]
    [InlineData("[ZoneTransfer]\r\nZoneId=0\r\n")] // This PC.
    [InlineData("[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=C:\\Users\\me\\Downloads\\photos.zip\r\n")] // Unpacked from a download.
    [InlineData("nonsense")]
    [InlineData("")]
    public void Other_marks_are_not_downloads(string contents) => Assert.False(DownloadMarks.Parse(contents).IsDownload);

    [Theory]
    [InlineData(@"C:\Users\me\Downloads\film.mp4", true)]
    [InlineData(@"C:\Users\me\Downloads\film.mp4.crdownload", false)]
    [InlineData(@"C:\Users\me\Downloads\~$report.docx", false)]
    [InlineData(@"C:\Users\me\Desktop\project\.git\config", false)]
    [InlineData(@"C:\Users\me\AppData\Local\x\y.zip", false)]
    public void Knows_what_is_worth_a_look(string path, bool expected) => Assert.Equal(expected, DownloadsWatcher.IsWorthALook(path));
}
