using Microsoft.Win32.SafeHandles;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Cluster.Services;

public static class AdoptionFileIdentity
{
    // Identity excludes mutable size and timestamps written by the guest or an image resize.
    public static string Read(string path)
    {
        EnsureNoLinks(path);
        IntPtr buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (OperatingSystem.IsLinux())
            {
                if (Statx(-100, path, 0x100, 0x0fff, buffer) != 0)
                {
                    throw new InvalidOperationException("The storage file identity could not be inspected.");
                }

                uint mask = unchecked((uint)Marshal.ReadInt32(buffer, 0));
                uint links = unchecked((uint)Marshal.ReadInt32(buffer, 16));
                int mode = unchecked((ushort)Marshal.ReadInt16(buffer, 28));
                if ((mask & 0x0905) != 0x0905 || links != 1 || (mode & 0xf000) != 0x8000)
                {
                    throw new InvalidOperationException("Storage must be a regular file with one link and a stable birth identity.");
                }

                return string.Create(CultureInfo.InvariantCulture, $"linux:{Marshal.ReadInt32(buffer, 136)}:{Marshal.ReadInt32(buffer, 140)}:{Marshal.ReadInt64(buffer, 32)}:{Marshal.ReadInt64(buffer, 80)}:{Marshal.ReadInt32(buffer, 88)}");
            }

            if (OperatingSystem.IsWindows())
            {
                using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!GetFileInformationByHandle(handle, buffer) || Marshal.ReadInt32(buffer, 40) != 1)
                {
                    throw new InvalidOperationException("Storage must have a stable identity and exactly one link.");
                }

                return string.Create(CultureInfo.InvariantCulture, $"windows:{Marshal.ReadInt32(buffer, 28)}:{Marshal.ReadInt32(buffer, 44)}:{Marshal.ReadInt32(buffer, 48)}:{Marshal.ReadInt64(buffer, 4)}");
            }

            throw new InvalidOperationException("Full adoption cannot verify storage identity on this platform.");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static void EnsureNoLinks(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            throw new InvalidOperationException("Storage must be an existing absolute regular file.");
        }

        FileInfo file = new(path);
        if ((file.Attributes & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0 || file.LinkTarget is not null)
        {
            throw new InvalidOperationException("Linked or special storage files are not supported.");
        }

        for (DirectoryInfo? directory = file.Directory; directory is not null; directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 || directory.LinkTarget is not null)
            {
                throw new InvalidOperationException("Storage paths cannot contain symbolic links or reparse points.");
            }
        }
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, IntPtr buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, IntPtr information);
}
