using Microsoft.Win32;

namespace Cache.App;

/// <summary>
/// Opening Cache when you sign in, through the same per-user list Task Manager
/// shows under Startup apps — so switching it off there works too.
/// </summary>
internal static class LaunchAtSignIn
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Name = "Cache";

    public static bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(Run);
            if (run?.GetValue(Name) is not string) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(Approved);
            // An odd first byte is Task Manager saying "disabled".
            return approved?.GetValue(Name) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
        }
    }

    public static void Set(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        if (enabled) run.SetValue(Name, $"\"{Environment.ProcessPath}\" {Program.BackgroundArgument}");
        else run.DeleteValue(Name, throwOnMissingValue: false);
        using var approved = Registry.CurrentUser.OpenSubKey(Approved, writable: true);
        approved?.DeleteValue(Name, throwOnMissingValue: false);
    }
}
