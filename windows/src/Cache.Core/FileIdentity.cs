using System.Runtime.InteropServices;
using Cache.Core.Interop;
using Microsoft.Win32.SafeHandles;

namespace Cache.Core;

/// <summary>
/// The number a drive gives a file for life. It survives a rename or a move
/// within the drive, which is how a download is followed to its new folder.
/// </summary>
public readonly record struct FileIdentity(ulong Volume, ulong Low, ulong High)
{
    public static FileIdentity? Of(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Of(handle);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static FileIdentity? Of(SafeFileHandle handle) =>
        Win32.GetFileInformationByHandleEx(handle, Win32.FileIdInfo, out var info, (uint)Marshal.SizeOf<Win32.FILE_ID_INFO>())
            ? new FileIdentity(info.VolumeSerialNumber, info.FileIdLow, info.FileIdHigh)
            : null;

    /// <summary>Where the file is now, on the drive it was last seen on. Null once it is gone or in the Recycle Bin.</summary>
    public string? Locate(string lastPath)
    {
        var root = Path.GetPathRoot(lastPath);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;

        using var drive = CreateFile(root, 0, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (drive.IsInvalid) return null;

        var descriptor = new FILE_ID_DESCRIPTOR { Size = (uint)Marshal.SizeOf<FILE_ID_DESCRIPTOR>(), Type = ExtendedFileId, Low = Low, High = High };
        using var file = OpenFileById(drive, descriptor, 0, ShareAll, IntPtr.Zero, 0);
        // A number can be handed to a new file on another drive; the drive has to match too.
        if (file.IsInvalid || Of(file) != this) return null;

        var buffer = new char[32_768];
        var length = GetFinalPathNameByHandle(file, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length) return null;
        var path = new string(buffer, 0, (int)length);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        return path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    private const uint ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000;
    private const uint ExtendedFileId = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_DESCRIPTOR
    {
        public uint Size;
        public uint Type;
        public ulong Low;
        public ulong High;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenFileById(SafeFileHandle hint, in FILE_ID_DESCRIPTOR id, uint access, uint share, IntPtr security, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
