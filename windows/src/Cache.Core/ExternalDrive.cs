using Cache.Core.Interop;

namespace Cache.Core;

/// <summary>
/// Tells a drive on a cable from one inside the PC. Windows calls a USB hard
/// disk "fixed", the same as the built-in one, so the drive itself is asked how
/// it is connected.
/// </summary>
internal static class ExternalDrive
{
    private const int FireWire = 4, Usb = 7, SdCard = 12;

    /// <param name="root">Such as <c>D:\</c>. A drive that doesn't answer counts as built in.</param>
    public static bool Is(string root)
    {
        // No access is asked for, only the question, so this needs no administrator.
        using var drive = Win32.CreateFile($@"\\.\{root[..2]}", 0, Win32.FILE_SHARE_READ_WRITE, IntPtr.Zero, Win32.OPEN_EXISTING, 0, IntPtr.Zero);
        if (drive.IsInvalid) return false;

        // STORAGE_PROPERTY_QUERY, all zero: "describe the device". The answer is
        // a STORAGE_DEVICE_DESCRIPTOR, with the kind of connection at byte 28.
        const int ConnectionAt = 28;
        byte[] question = new byte[12], answer = new byte[1024];
        return Win32.DeviceIoControl(drive, Win32.IOCTL_STORAGE_QUERY_PROPERTY, question, question.Length, answer, answer.Length, out var length, IntPtr.Zero)
            && length >= ConnectionAt + sizeof(int)
            && BitConverter.ToInt32(answer, ConnectionAt) is FireWire or Usb or SdCard;
    }
}
