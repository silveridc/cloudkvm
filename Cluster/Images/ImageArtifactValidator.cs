using Cluster.Services;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cluster.Images;

internal sealed class ImageArtifactValidator(ImageTransferOptions options)
{
    internal const string ValidationVersion = "qcow2-strict-v1";

    internal async Task<(string Identity, long VirtualSize)> ValidateAsync(string path, ImageTransferReceipt receipt, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CreateTimeout(receipt, cancellationToken);
        string identity = ImageFileDurability.ReadSealedIdentity(path);
        long virtualSize = await InspectBytesAsync(path, receipt, timeout.Token);
        if (identity != ImageFileDurability.ReadSealedIdentity(path))
        {
            throw new InvalidOperationException("The image file changed during validation.");
        }

        using JsonDocument info = JsonDocument.Parse(await RunAsync(path, "info", timeout.Token));
        JsonElement root = info.RootElement;
        if (!root.TryGetProperty("format", out JsonElement format) || format.GetString() != "qcow2"
            || !root.TryGetProperty("virtual-size", out JsonElement size) || size.GetInt64() != virtualSize
            || root.TryGetProperty("backing-filename", out _) || root.TryGetProperty("full-backing-filename", out _)
            || root.TryGetProperty("data-file", out _)
            || (root.TryGetProperty("encrypted", out JsonElement encrypted) && encrypted.GetBoolean())
            || (root.TryGetProperty("snapshots", out JsonElement snapshots) && snapshots.GetArrayLength() != 0))
        {
            throw new InvalidOperationException("The image tool reported unsupported qcow2 features.");
        }

        using JsonDocument check = JsonDocument.Parse(await RunAsync(path, "check", timeout.Token));
        foreach (string field in new[] { "check-errors", "corruptions", "leaks" })
        {
            if (check.RootElement.TryGetProperty(field, out JsonElement value) && value.GetInt64() != 0)
            {
                throw new InvalidOperationException("The qcow2 consistency check did not pass.");
            }
        }

        // Rehash after untrusted tooling, not merely a metadata/mtime comparison.
        long checkedSize = await InspectBytesAsync(path, receipt, timeout.Token);
        if (checkedSize != virtualSize || identity != ImageFileDurability.ReadSealedIdentity(path))
        {
            throw new InvalidOperationException("The image file identity or content changed during validation.");
        }

        return (identity, virtualSize);
    }

    internal async Task VerifyAsync(string path, ImageTransferReceipt receipt, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CreateTimeout(receipt, cancellationToken);
        if (receipt.FileIdentity.Length == 0 || receipt.FileIdentity != ImageFileDurability.ReadSealedIdentity(path))
        {
            throw new InvalidOperationException("The approved image replica file identity no longer matches.");
        }

        long virtualSize = await InspectBytesAsync(path, receipt, timeout.Token);
        if (receipt.VirtualSizeBytes != virtualSize || receipt.FileIdentity != ImageFileDurability.ReadSealedIdentity(path))
        {
            throw new InvalidOperationException("The approved image replica changed during verification.");
        }
    }

    private CancellationTokenSource CreateTimeout(ImageTransferReceipt receipt, CancellationToken cancellationToken)
    {
        TimeSpan remaining = TimeSpan.FromSeconds(options.ValidationTimeoutSeconds);
        if (receipt.State is not (ImageTransferState.Ready or ImageTransferState.Unknown))
        {
            TimeSpan overall = receipt.CreatedAt.AddSeconds(options.OverallTimeoutSeconds) - DateTimeOffset.UtcNow;
            if (overall <= TimeSpan.Zero)
            {
                throw new InvalidOperationException("The image transfer exceeded its overall deadline.");
            }

            remaining = overall < remaining ? overall : remaining;
        }

        CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(remaining);
        return timeout;
    }

    private async Task<long> InspectBytesAsync(string path, ImageTransferReceipt receipt, CancellationToken cancellationToken)
    {
        (long _, long virtualSize, string sha256) = await ReadMetadataAsync(path, receipt.PhysicalSizeBytes, cancellationToken);
        if (!string.Equals(sha256, receipt.Sha256, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The actual image bytes do not match the approved SHA-256.");
        }

        return virtualSize;
    }

    // Discovery supplies metadata only. Registration independently validates the exact bytes in the sandbox.
    internal async Task<(long Size, long VirtualSize, string Sha256)> ReadMetadataAsync(string path, long? expectedSize, CancellationToken cancellationToken)
    {
        AdoptionFileIdentity.EnsureNoLinks(path);
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        long size = stream.Length;
        if (size < 104 || size > options.MaximumPhysicalBytes || (expectedSize.HasValue && expectedSize != size))
        {
            throw new InvalidOperationException("The image byte length does not match its immutable metadata.");
        }

        byte[] header = new byte[104];
        await stream.ReadExactlyAsync(header, cancellationToken);
        long virtualSize = InspectHeader(header, stream.Length);
        await InspectExtensionsAsync(stream, header, cancellationToken);
        stream.Position = 0;
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return (size, virtualSize, Convert.ToHexStringLower(hash));
    }

    private long InspectHeader(byte[] header, long physicalSize)
    {
        ReadOnlySpan<byte> bytes = header;
        uint version = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
        uint clusterBits = BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]);
        ulong virtualSize = BinaryPrimitives.ReadUInt64BigEndian(bytes[24..]);
        if (BinaryPrimitives.ReadUInt32BigEndian(bytes) != 0x514649fb || version is not (2 or 3)
            || BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]) != 0 || BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]) != 0
            || clusterBits is < 9 or > 21 || virtualSize == 0 || virtualSize > (ulong)options.MaximumVirtualBytes
            || BinaryPrimitives.ReadUInt32BigEndian(bytes[32..]) != 0
            || BinaryPrimitives.ReadUInt32BigEndian(bytes[60..]) != 0 || BinaryPrimitives.ReadUInt64BigEndian(bytes[64..]) != 0)
        {
            throw new InvalidOperationException("The primitive qcow2 header is unsafe or unsupported.");
        }

        long clusterSize = 1L << (int)clusterBits;
        uint l1Size = BinaryPrimitives.ReadUInt32BigEndian(bytes[36..]);
        ulong l1Offset = BinaryPrimitives.ReadUInt64BigEndian(bytes[40..]);
        ulong refcountOffset = BinaryPrimitives.ReadUInt64BigEndian(bytes[48..]);
        uint refcountClusters = BinaryPrimitives.ReadUInt32BigEndian(bytes[56..]);
        if (physicalSize < clusterSize || l1Size == 0 || l1Offset == 0 || refcountOffset == 0 || refcountClusters == 0
            || l1Offset % (ulong)clusterSize != 0 || refcountOffset % (ulong)clusterSize != 0
            || l1Offset > (ulong)physicalSize || (ulong)l1Size * 8 > (ulong)physicalSize - l1Offset
            || refcountOffset > (ulong)physicalSize || (ulong)refcountClusters * (ulong)clusterSize > (ulong)physicalSize - refcountOffset
            || (version == 3 && (BinaryPrimitives.ReadUInt64BigEndian(bytes[72..]) != 0
                || BinaryPrimitives.ReadUInt64BigEndian(bytes[80..]) != 0 || BinaryPrimitives.ReadUInt64BigEndian(bytes[88..]) != 0
                || BinaryPrimitives.ReadUInt32BigEndian(bytes[96..]) != 4 || BinaryPrimitives.ReadUInt32BigEndian(bytes[100..]) != 104)))
        {
            throw new InvalidOperationException("The qcow2 metadata uses unsupported features or invalid boundaries.");
        }

        return checked((long)virtualSize);
    }

    private static async Task InspectExtensionsAsync(FileStream stream, byte[] header, CancellationToken cancellationToken)
    {
        uint version = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        uint clusterBits = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20));
        long end = 1L << (int)clusterBits;
        stream.Position = version == 3 ? 104 : 72;
        byte[] extension = new byte[8];
        for (int count = 0; count < 128 && stream.Position <= end - 8; count++)
        {
            await stream.ReadExactlyAsync(extension, cancellationToken);
            uint magic = BinaryPrimitives.ReadUInt32BigEndian(extension);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(extension.AsSpan(4));
            if (magic == 0 && length == 0)
            {
                return;
            }

            // The descriptive feature-name table has no references or executable semantics.
            // Backing format, external data, bitmaps, crypto and all unknown extensions fail closed.
            if (magic != 0x6803f857 || length > 65536 || length % 48 != 0 || length > end - stream.Position)
            {
                throw new InvalidOperationException("The qcow2 header contains an unsupported extension.");
            }

            stream.Position += (length + 7L) & ~7L;
        }

        throw new InvalidOperationException("The qcow2 header extension list is not bounded and terminated.");
    }

    private async Task<string> RunAsync(string path, string operation, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux() || !IsApprovedTool(options.BubblewrapPath, "/usr/bin/bwrap")
            || !IsApprovedTool(options.PrlimitPath, "/usr/bin/prlimit") || !IsApprovedTool(options.QemuImgPath, "/usr/bin/qemu-img")
            || !ImageFileDurability.IsUnprivilegedSandbox(options.SandboxUid, options.SandboxGid))
        {
            throw new InvalidOperationException("Linux bubblewrap, prlimit and qemu-img are required for isolated image validation.");
        }

        using Process process = new() { StartInfo = CreateStartInfo(path, operation) };
        if (!process.Start())
        {
            throw new InvalidOperationException("The isolated qcow2 validator could not start.");
        }

        using CancellationTokenRegistration cancellation = cancellationToken.Register(() => Kill(process));
        Task<string> output = ReadBoundedAsync(process.StandardOutput, options.MaximumToolOutputBytes, process, cancellationToken);
        Task<string> error = ReadBoundedAsync(process.StandardError, options.MaximumToolOutputBytes, process, cancellationToken);
        try
        {
            await Task.WhenAll(output, error, process.WaitForExitAsync(cancellationToken));
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException("The isolated qcow2 validator did not complete successfully.");
            }

            return await output;
        }
        finally
        {
            Kill(process);
        }
    }

    private ProcessStartInfo CreateStartInfo(string path, string operation)
    {
        ProcessStartInfo start = new(options.PrlimitPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = "/",
        };
        start.Environment.Clear();
        start.Environment["LANG"] = "C";
        string[] limits =
        [
            $"--as={options.SandboxMemoryBytes.ToString(CultureInfo.InvariantCulture)}",
            $"--cpu={options.SandboxCpuSeconds.ToString(CultureInfo.InvariantCulture)}",
            "--fsize=0", "--nofile=64", "--core=0", "--", options.BubblewrapPath,

            // --unshare-all does not guarantee a user namespace for a privileged caller.
            "--unshare-all", "--unshare-user", "--die-with-parent", "--new-session", "--clearenv", "--cap-drop", "ALL",
            "--disable-userns", "--assert-userns-disabled",
            "--uid", options.SandboxUid.ToString(CultureInfo.InvariantCulture), "--gid", options.SandboxGid.ToString(CultureInfo.InvariantCulture),
            "--ro-bind", "/usr", "/usr", "--ro-bind-try", "/lib", "/lib", "--ro-bind-try", "/lib64", "/lib64",
            "--dir", "/input", "--ro-bind", path, "/input/image.qcow2", "--proc", "/proc", "--dev", "/dev",
            "--tmpfs", "/tmp", "--chdir", "/input", "--setenv", "LANG", "C", "--", options.PrlimitPath,

            // Apply NPROC after namespace setup and UID isolation; the service's threads share the outer UID quota.
            $"--nproc={options.SandboxProcessLimit.ToString(CultureInfo.InvariantCulture)}", "--", options.QemuImgPath,
            operation, "--output=json", "-f", "qcow2", "/input/image.qcow2",
        ];
        foreach (string argument in limits)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private static bool IsApprovedTool(string configured, string expected)
    {
        if (configured != expected || !File.Exists(configured))
        {
            return false;
        }

        AdoptionFileIdentity.EnsureNoLinks(configured);
        ImageFileDurability.EnsureTrustedFile(configured);
        if (OperatingSystem.IsLinux() && (File.GetUnixFileMode(configured) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite | UnixFileMode.SetUser | UnixFileMode.SetGroup)) != 0)
        {
            return false;
        }

        return true;
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maximumBytes, Process process, CancellationToken cancellationToken)
    {
        StringBuilder result = new();
        char[] buffer = new char[4096];
        int bytes = 0;
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
            {
                return result.ToString();
            }

            bytes = checked(bytes + Encoding.UTF8.GetByteCount(buffer.AsSpan(0, read)));
            if (bytes > maximumBytes)
            {
                Kill(process);
                throw new InvalidOperationException("The isolated qcow2 validator exceeded its output limit.");
            }

            result.Append(buffer, 0, read);
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process may exit between the state check and the kill.
        }
    }
}
