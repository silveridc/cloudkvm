using System.Runtime.InteropServices;
using System.Text;

namespace Cluster.Services;

public sealed class VmOperationsBootOptions
{
    public const string SectionName = "VmOperations";

    public bool Enabled { get; init; }

    public string StateDirectory { get; init; } = "/var/lib/kvmcontrol/vm-operations";

    // Starting an agent late in a boot must not revive manually stopped guests.
    public int StartupWindowSeconds { get; init; } = 300;
}

public interface IVmBootFence
{
    bool TryClaim(string bootId);
}

// A shared private host-local directory is required across all agents on the same host.
public sealed class VmOperationsBootFence(IOptions<VmOperationsBootOptions> options) : IVmBootFence
{
    public bool TryClaim(string bootId)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("The VM boot fence requires Linux ownership checks.");
        }

        if (!Guid.TryParseExact(bootId, "D", out Guid boot) || boot == Guid.Empty || !Path.IsPathFullyQualified(options.Value.StateDirectory))
        {
            throw new InvalidOperationException("A valid boot ID and absolute VM state directory are required.");
        }

        string directory = Path.GetFullPath(options.Value.StateDirectory);
        CheckDirectoryTree(directory);
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        CheckDirectoryTree(directory);
        CheckIdentity(directory, directory: true, isPrivate: true);
        string path = Path.Combine(directory, $"boot-{boot:D}.fence");
        FileStream stream;
        try
        {
            stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }
        catch (IOException) when (File.Exists(path))
        {
            CheckIdentity(path, directory: false, isPrivate: true);
            return false;
        }

        using (stream)
        {
            CheckIdentity(path, directory: false, isPrivate: true);
            stream.Write(Encoding.UTF8.GetBytes($"{boot:D}\n"));

            // The fence is durable before the first host action; failures consume this boot.
            stream.Flush(flushToDisk: true);
        }

        return true;
    }

    private static void CheckDirectoryTree(string path)
    {
        for (DirectoryInfo? current = new(path); current is not null; current = current.Parent)
        {
            if (current.LinkTarget is not null || (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0))
            {
                throw new InvalidOperationException("VM state paths cannot contain links.");
            }

            if (current.Exists)
            {
                CheckIdentity(current.FullName, directory: true, isPrivate: false);
            }
            else if (File.Exists(current.FullName))
            {
                throw new InvalidOperationException("VM state directory paths cannot contain files.");
            }
        }
    }

    private static void CheckIdentity(string path, bool directory, bool isPrivate)
    {
        IntPtr buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (Statx(-100, path, 0x100, 0x07ff, buffer) != 0)
            {
                throw new InvalidOperationException("VM boot fence identity could not be inspected.");
            }

            uint mask = unchecked((uint)Marshal.ReadInt32(buffer, 0));
            uint uid = unchecked((uint)Marshal.ReadInt32(buffer, 20));
            uint links = unchecked((uint)Marshal.ReadInt32(buffer, 16));
            int mode = unchecked((ushort)Marshal.ReadInt16(buffer, 28));
            bool trustedOwner = uid == GetEffectiveUserId();
            bool stickyRootParent = directory && !isPrivate && uid == 0 && (mode & 0x200) != 0;
            if ((mask & 0x000f) != 0x000f || (mode & 0xf000) != (directory ? 0x4000 : 0x8000)
                || (isPrivate ? !trustedOwner || (mode & 0x003f) != 0 : (!trustedOwner && uid != 0) || ((mode & 0x0012) != 0 && !stickyRootParent))
                || (!directory && links != 1))
            {
                throw new InvalidOperationException("VM boot fence paths require trusted ownership, private modes and regular unlinked files.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, IntPtr buffer);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
