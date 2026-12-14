using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HotelDruid.Api.Services;

/// <summary>
/// A new Windows folder is marked case-sensitive so NTFS does not invent an 8.3 name for every file.
/// A folder that already has files is left as it is.
/// </summary>
static class CaseSensitiveFolder
{
    const int FileCaseSensitiveInfo = 23;
    const uint CaseSensitiveDirectory = 1;
    const uint BackupSemantics = 0x02000000;
    const uint WriteAttributes = 0x100;

    public static void Ensure(string path)
    {
        if (Directory.Exists(path))
            return;
        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            using var handle = CreateFile(path, WriteAttributes, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid)
                return;
            var info = new Info { Flags = CaseSensitiveDirectory };
            SetFileInformationByHandle(handle, FileCaseSensitiveInfo, ref info, Marshal.SizeOf<Info>());
        }
        catch (Exception)
        {
            // The hotel is stored either way.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Info
    {
        public uint Flags;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int fileInformationClass, ref Info info, int size);
}
