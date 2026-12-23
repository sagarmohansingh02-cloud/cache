using System.Diagnostics;
using System.Text;

namespace Cache.Core;

/// <summary>
/// Reads the text in pictures, one at a time, each in a short-lived copy of
/// Cache that exits when it is done. The recogniser holds on to a lot of memory
/// once it has loaded, and an app that runs all day shouldn't.
///
/// Recognition never holds up a capture: the clip is saved and on screen first,
/// and its text arrives a moment later.
/// </summary>
public sealed class OcrService(string executable)
{
    public const string Argument = "--read-text";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(45);

    private readonly Queue<(Guid Id, string Path)> _waiting = new();
    private readonly Lock _gate = new();
    private bool _isWorking;

    /// <summary>Off once Windows says it has no recognition language, so it isn't asked again for every picture.</summary>
    public bool IsAvailable { get; private set; } = true;

    /// <summary>Raised on a background thread.</summary>
    public event Action<Guid, string>? Recognized;

    public void Enqueue(Guid id, string path)
    {
        lock (_gate)
        {
            if (!IsAvailable) return;
            _waiting.Enqueue((id, path));
            if (_isWorking) return;
            _isWorking = true;
        }
        _ = Task.Run(WorkAsync);
    }

    private async Task WorkAsync()
    {
        while (true)
        {
            (Guid Id, string Path) next;
            lock (_gate)
            {
                if (!IsAvailable) _waiting.Clear();
                if (!_waiting.TryDequeue(out next))
                {
                    _isWorking = false;
                    return;
                }
            }
            try
            {
                if (await ReadAsync(next.Path).ConfigureAwait(false) is { } text) Recognized?.Invoke(next.Id, text);
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Trace.TraceWarning($"Cache: text recognition failed — {e.Message}");
            }
        }
    }

    private async Task<string?> ReadAsync(string path)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(path);

        using var process = Process.Start(start);
        if (process is null) return null;
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* Already finished. */ }

        using var timeout = new CancellationTokenSource(Patience);
        try
        {
            var text = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode == OcrReader.NoLanguage) IsAvailable = false;
            return process.ExitCode == 0 ? text.Trim() : null;
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            return null;
        }
    }
}
