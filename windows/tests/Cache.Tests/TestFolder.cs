namespace Cache.Tests;

/// <summary>A folder of its own for one test, gone afterwards.</summary>
internal sealed class TestFolder : IDisposable
{
    /// <summary>Beside the tests, not in Temp: that is inside AppData, where Cache rightly never looks for downloads.</summary>
    public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(AppContext.BaseDirectory, "Scratch", Guid.NewGuid().ToString("N")[..8])).FullName;

    public string this[string name] => System.IO.Path.Combine(Path, name);

    public static string Fixture(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static async Task<bool> Eventually(Func<bool> condition, int seconds = 10)
    {
        for (var i = 0; i < seconds * 20; i++)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { /* Something still has a file open; it is only the build folder. */ }
    }
}
