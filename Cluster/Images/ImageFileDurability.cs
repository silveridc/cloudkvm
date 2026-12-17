using Cluster.Services;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Cluster.Images;

internal static class ImageFileDurability
{
    internal static string ReadSealedIdentity(string path)
    {
        string stable = AdoptionFileIdentity.Read(path);
        EnsureTrustedFile(path);
        if (!OperatingSystem.IsLinux())
        {
            FileInfo file = new(path);
            return string.Create(CultureInfo.InvariantCulture, $"{stable}:{file.Length}:{file.LastWriteTimeUtc.Ticks}");
        }

        IntPtr buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (Statx(-100, path, 0x100, 0x0fff, buffer) != 0 || (Marshal.ReadInt32(buffer, 0) & 0x240) != 0x240)
            {
                throw new IOException("The image file size and modification identity could not be read.");
            }

            // ctime deliberately excluded: rename/chmod can change it without changing the approved artifact.
            return string.Create(CultureInfo.InvariantCulture, $"{stable}:{Marshal.ReadInt64(buffer, 40)}:{Marshal.ReadInt64(buffer, 112)}:{Marshal.ReadInt32(buffer, 120)}");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static bool MatchesOriginalFile(string path, string storedIdentity)
    {
        string current = AdoptionFileIdentity.Read(path);
        return storedIdentity == current || storedIdentity.StartsWith(current + ":", StringComparison.Ordinal);
    }

    internal static void EnsureSameDevice(string source, string destinationDirectory)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException("Durable atomic image publication requires Linux filesystem semantics.");
        }

        (int Major, int Minor, long Mount) sourceDevice = Device(source);
        (int Major, int Minor, long Mount) destinationDevice = Device(destinationDirectory);
        if (sourceDevice != destinationDevice)
        {
            throw new InvalidOperationException("Image staging and publication must reside on the same filesystem.");
        }
    }

    internal static bool IsUnprivilegedSandbox(int uid, int gid)
    {
        return OperatingSystem.IsLinux() && uid > 0 && gid > 0
            && unchecked((uint)uid) != GetEffectiveUserId() && unchecked((uint)gid) != GetEffectiveGroupId();
    }

    internal static void EnsureTrustedFile(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        IntPtr buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (Statx(-100, path, 0x100, 0x0fff, buffer) != 0)
            {
                throw new IOException("The image artifact ownership could not be inspected.");
            }

            int mode = unchecked((ushort)Marshal.ReadInt16(buffer, 28));
            uint owner = unchecked((uint)Marshal.ReadInt32(buffer, 20));
            uint effectiveUser = GetEffectiveUserId();
            if ((mode & 0xf000) != 0x8000 || (mode & 0x12) != 0 || (owner != 0 && owner != effectiveUser))
            {
                throw new InvalidOperationException("Image artifact ownership must be trusted and non-writable by group or other users.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static void EnsureTrustedDirectory(string path, bool privateDirectory)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        IntPtr buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (Statx(-100, path, 0x100, 0x0fff, buffer) != 0)
            {
                throw new IOException("An image storage ancestor could not be inspected.");
            }

            int mode = unchecked((ushort)Marshal.ReadInt16(buffer, 28));
            uint owner = unchecked((uint)Marshal.ReadInt32(buffer, 20));
            uint effectiveUser = GetEffectiveUserId();
            if ((mode & 0xf000) != 0x4000 || (mode & 0x12) != 0 || (owner != 0 && owner != effectiveUser)
                || (privateDirectory && (mode & 0x3f) != 0))
            {
                throw new InvalidOperationException("Image storage ancestors must be trusted, non-writable directories; staging must be private.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static void FlushDirectory(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException("Durable image publication requires Linux directory fsync.");
        }

        // O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC; only the private configured roots are opened.
        int descriptor = Open(path, 0x10000 | 0x20000 | 0x80000);
        if (descriptor < 0)
        {
            throw new IOException("The image directory could not be opened for durable publication.");
        }

        try
        {
            if (Fsync(descriptor) != 0)
            {
                throw new IOException("The image publication directory could not be durably flushed.");
            }
        }
        finally
        {
            Close(descriptor);
        }
    }

    private static (int Major, int Minor, long Mount) Device(string path)
    {
        IntPtr buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (Statx(-100, path, 0x100, 0x1fff, buffer) != 0 || (Marshal.ReadInt32(buffer, 0) & 0x1000) == 0)
            {
                throw new IOException("The image publication filesystem and mount identity could not be verified.");
            }

            return (Marshal.ReadInt32(buffer, 136), Marshal.ReadInt32(buffer, 140), Marshal.ReadInt64(buffer, 144));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("libc", EntryPoint = "getegid")]
    private static extern uint GetEffectiveGroupId();

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, IntPtr buffer);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Fsync(int descriptor);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int descriptor);
}
