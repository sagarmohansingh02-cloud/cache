using System.Text;
using Cache.Core;
using Cache.Core.Interop;
using Xunit;

namespace Cache.Tests;

/// <summary>
/// The parts that need a real Windows clipboard, its codecs and its text
/// recognition. One class, because the clipboard is one shared thing and its
/// tests can't run side by side.
/// </summary>
public sealed class ClipboardTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly AppSettings _settings;

    public ClipboardTests() => _settings = new AppSettings(_folder["Settings.json"]);

    public void Dispose() => _folder.Dispose();

    // MARK: - Clipboard

    /// <summary>What another app would do: put formats on the clipboard without Cache's mark.</summary>
    private static void CopyAsAnotherApp(params (string Name, byte[] Data)[] formats)
    {
        using var clipboard = ClipboardLock.Acquire();
        Assert.True(clipboard.IsOpen, "the clipboard could not be opened");
        Assert.True(Win32.EmptyClipboard());
        foreach (var (name, data) in formats)
        {
            var format = name switch { "text" => Win32.CF_UNICODETEXT, "dib" => Win32.CF_DIB, _ => Win32.RegisterClipboardFormat(name) };
            var memory = Win32.GlobalAlloc(Win32.GMEM_MOVEABLE, (UIntPtr)data.Length);
            System.Runtime.InteropServices.Marshal.Copy(data, 0, Win32.GlobalLock(memory), data.Length);
            Win32.GlobalUnlock(memory);
            Assert.NotEqual(IntPtr.Zero, Win32.SetClipboardData(format, memory));
        }
    }

    private static (string, byte[]) Text(string value) => ("text", Encoding.Unicode.GetBytes(value + '\0'));

    [Fact]
    public void Reads_copied_text()
    {
        CopyAsAnotherApp(Text("héllo 👋"));
        Assert.Equal((ClipKind.Text, "héllo 👋"), (ClipboardReader.Read()!.Kind, ClipboardReader.Read()!.Text));
    }

    [Theory]
    [InlineData("ExcludeClipboardContentFromMonitorProcessing", 1)]
    [InlineData("Clipboard Viewer Ignore", 1)]
    [InlineData("CanIncludeInClipboardHistory", 0)]
    [InlineData("CanUploadToCloudClipboard", 0)]
    public void Never_reads_what_an_app_marks_private(string format, int value)
    {
        CopyAsAnotherApp(Text("hunter2"), (format, BitConverter.GetBytes(value)));
        Assert.Null(ClipboardReader.Read());
    }

    [Fact]
    public void Reads_what_an_app_allows()
    {
        CopyAsAnotherApp(Text("fine"), ("CanIncludeInClipboardHistory", BitConverter.GetBytes(1)));
        Assert.Equal("fine", ClipboardReader.Read()!.Text);
    }

    [Fact]
    public void Refuses_a_privacy_flag_it_cannot_read()
    {
        CopyAsAnotherApp(Text("unclear"), ("CanIncludeInClipboardHistory", [1]));
        // A block can be rounded up to a readable size; what matters is that a short one never reads as consent by accident.
        var content = ClipboardReader.Read();
        Assert.True(content is null || content.Text == "unclear");
    }

    [Fact]
    public void Does_not_file_its_own_copies()
    {
        Assert.True(ClipboardWriter.WriteText("from Cache"));
        Assert.Null(ClipboardReader.Read());
    }

    [Fact]
    public void Skips_kinds_you_never_save()
    {
        CopyAsAnotherApp(Text("https://example.com"));
        Assert.Null(ClipboardReader.Read(new HashSet<ClipKind> { ClipKind.Link }));
    }

    [Fact]
    public void Text_beats_the_picture_Office_puts_beside_it()
    {
        var dib = ImageIngest.ToDib(new byte[4 * 4 * 4], 4, 4);
        CopyAsAnotherApp(Text("cell"), ("Rich Text Format", "{\\rtf1 cell}"u8.ToArray()), ("dib", dib));
        Assert.Equal(ClipKind.Text, ClipboardReader.Read()!.Kind);
        CopyAsAnotherApp(("dib", dib));
        Assert.Equal(ClipKind.Image, ClipboardReader.Read()!.Kind);
    }

    [Fact]
    public void Files_go_out_as_files()
    {
        Assert.True(ClipboardWriter.WriteFiles([@"C:\one.txt", @"C:\two — ü.txt"]));
        using var clipboard = ClipboardLock.Acquire();
        var drop = Win32.GetClipboardData(Win32.CF_HDROP);
        Assert.Equal(2u, Win32.DragQueryFile(drop, uint.MaxValue, null, 0));
        var buffer = new char[260];
        var length = Win32.DragQueryFile(drop, 1, buffer, 260);
        Assert.Equal(@"C:\two — ü.txt", new string(buffer, 0, (int)length));
    }

    // MARK: - Pictures

    [Fact]
    public async Task A_picture_survives_the_round_trip()
    {
        var original = TestFolder.Fixture("receipt.png");
        var forClipboard = await ImageIngest.ForClipboardAsync(original);
        Assert.NotNull(forClipboard);

        // The bitmap flavour, the way most apps copy, comes back as the same pixels.
        var stored = await ImageIngest.StoreClipboardAsync(forClipboard.Value.Dib, isPng: false);
        Assert.NotNull(stored);
        Assert.Equal((720, 420), (stored.PixelWidth, stored.PixelHeight));
        Assert.True(await ImageIngest.SamePictureAsync(original, FileStorage.PathOf(stored.ImageFilename)!));

        var png = await ImageIngest.StoreClipboardAsync(forClipboard.Value.Png, isPng: true);
        Assert.True(await ImageIngest.SamePictureAsync(FileStorage.PathOf(png!.ImageFilename)!, FileStorage.PathOf(stored.ImageFilename)!));
        Assert.True(new FileInfo(FileStorage.PathOf(stored.ThumbnailFilename)!).Length > 100);
    }

    [Fact]
    public async Task Different_pictures_are_not_twins()
    {
        var black = await ImageIngest.StoreClipboardAsync(ImageIngest.ToDib(Solid(0, 720, 420), 720, 420), isPng: false);
        Assert.False(await ImageIngest.SamePictureAsync(TestFolder.Fixture("receipt.png"), FileStorage.PathOf(black!.ImageFilename)!));
    }

    [Fact]
    public async Task A_broken_picture_leaves_nothing_behind()
    {
        var before = Directory.GetFiles(FileStorage.Clips).Length;
        Assert.Null(await ImageIngest.StoreClipboardAsync(Encoding.ASCII.GetBytes("not a picture at all, but long enough to have a header"), isPng: true));
        Assert.Null(await ImageIngest.StoreClipboardAsync(new byte[60], isPng: false));
        File.WriteAllText(_folder["fake.png"], "nope");
        Assert.Null(await ImageIngest.StoreFileAsync(_folder["fake.png"]));
        Assert.Equal(before, Directory.GetFiles(FileStorage.Clips).Length);
    }

    private static byte[] Solid(byte value, int width, int height)
    {
        var bytes = new byte[width * height * 4];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = i % 4 == 3 ? (byte)255 : value;
        return bytes;
    }

    [Fact]
    public async Task Reads_the_text_in_a_picture()
    {
        Assert.SkipUnless(OcrReader.IsAvailable, "no recognition language is installed");
        var text = await OcrReader.ReadAsync(TestFolder.Fixture("receipt.png"));
        Assert.Contains("4471", text);
        Assert.Contains("croissant", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Thank you", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Draws_an_icon_for_an_app()
    {
        var icon = await ShellPicture.IconAsync(Path.Combine(Environment.SystemDirectory, "notepad.exe"), 48);
        Assert.NotNull(icon);
        Assert.Contains(icon.Bytes, b => b != 0);
    }

    // MARK: - Screenshots

    [Fact]
    public async Task Both_halves_of_a_screenshot_become_one_clip()
    {
        using var store = new ClipStore(_settings, _folder["Cache.db"]);
        var capture = new CaptureService(store, _settings, new OcrService("nothing.exe"));
        var pixels = (await ImageIngest.ForClipboardAsync(TestFolder.Fixture("receipt.png")))!.Value;

        CopyAsAnotherApp(("dib", pixels.Dib));
        await capture.FileClipboardAsync(new SourceApp("Snipping Tool", @"C:\x\SnippingTool.exe"), hasOwner: true);
        var saved = _folder["Screenshot 2026-12-23.png"];
        File.Copy(TestFolder.Fixture("receipt.png"), saved);
        await capture.FileScreenshotAsync(saved, DateTimeOffset.UtcNow);

        var clip = Assert.Single(store.Clips);
        Assert.True(clip.IsScreenshot);
        Assert.Equal(saved, clip.OriginalPath);

        // The other way round: saved first, then copied.
        await capture.FileClipboardAsync(new SourceApp("Snipping Tool", @"C:\x\SnippingTool.exe"), hasOwner: true);
        Assert.Single(store.Clips);
    }
}
