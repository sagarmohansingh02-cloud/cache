using System.Text;
using Cache.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Cache.App;

/// <summary>The way in. Most launches are the app; some are a few hundred milliseconds of reading the text in one picture.</summary>
public static class Program
{
    public const string BackgroundArgument = "--background";
    public const string QuitArgument = "--quit";

    [STAThread]
    public static int Main(string[] arguments)
    {
        if (arguments is [OcrService.Argument, var picture]) return ReadText(picture);

        // One history, one copy of the app. A copy with a data folder of its own is a separate one.
        var name = "Cache-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(FileStorage.Root.ToUpperInvariant())))[..16];
        using var single = new Mutex(initiallyOwned: true, @"Local\" + name, out var isFirst);
        if (!isFirst)
        {
            if (arguments.Contains(QuitArgument)) HostWindow.Tell(name, HostWindow.QuitMessage);
            else if (!arguments.Contains(BackgroundArgument)) HostWindow.Tell(name, HostWindow.OpenMessage);
            return 0;
        }
        if (arguments.Contains(QuitArgument)) return 0;

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callback =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(name, startsQuietly: arguments.Contains(BackgroundArgument));
        });
        GC.KeepAlive(single);
        return 0;
    }

    private static int ReadText(string picture)
    {
        try
        {
            var text = OcrReader.ReadAsync(picture).GetAwaiter().GetResult();
            if (text is null) return OcrReader.NoLanguage;
            using var output = Console.OpenStandardOutput();
            output.Write(Encoding.UTF8.GetBytes(text));
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return 1;
        }
    }
}
