using System.Runtime.CompilerServices;
using Cache.Core;

namespace Cache.Tests;

internal static class ModuleSetup
{
    /// <summary>Before anything asks where Cache keeps its files: never in the real history.</summary>
    [ModuleInitializer]
    internal static void UseAFolderOfOurOwn() =>
        Environment.SetEnvironmentVariable(FileStorage.DataFolderVariable, Directory.CreateTempSubdirectory("cache-test-data-").FullName);
}
