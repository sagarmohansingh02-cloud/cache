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
            if (arguments.Contains(QuitArgument))
            {
                // The installer is waiting for the files, so this returns once they are free.
                TellRunningCopy(name, HostWindow.QuitMessage);
                try { single.WaitOne(TimeSpan.FromSeconds(8)); }
                catch (AbandonedMutexException) { /* Gone, which is all that was asked. */ }
            }
            else if (!arguments.Contains(BackgroundArgument)) TellRunningCopy(name, HostWindow.OpenMessage);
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

    /// <summary>The other copy may have started a moment ago and have no window to be told through yet.</summary>
    private static void TellRunningCopy(string name, uint message)
    {
        for (var attempt = 0; attempt < 100 && !HostWindow.Tell(name, message); attempt++) Thread.Sleep(100);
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
