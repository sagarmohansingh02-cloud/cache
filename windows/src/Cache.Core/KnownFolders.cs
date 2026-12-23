using System.Runtime.InteropServices;
using Cache.Core.Interop;

namespace Cache.Core;

/// <summary>Where Windows keeps things — asked for each time, so a moved or redirected folder is followed.</summary>
public static class KnownFolders
{
    public static string Downloads =>
        Lookup(Win32.FOLDERID_Downloads) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public static string Screenshots =>
        Lookup(Win32.FOLDERID_Screenshots) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    private static string? Lookup(Guid id)
    {
        // KF_FLAG_DONT_VERIFY: the answer is wanted even before the folder has been made.
        const uint DontVerify = 0x4000;
        var result = Win32.SHGetKnownFolderPath(id, DontVerify, IntPtr.Zero, out var pointer);
        try { return result == 0 ? Marshal.PtrToStringUni(pointer) : null; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }
}
