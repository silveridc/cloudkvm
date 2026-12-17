namespace Cluster.Images;

public sealed class ImageTransferOptions
{
    public const string SectionName = "ImageTransfer";

    public string ImageDirectory { get; set; } = "/var/lib/kvmcontrol/images";

    public long MaximumPhysicalBytes { get; init; } = 64L * 1024 * 1024 * 1024;

    public long MaximumVirtualBytes { get; init; } = 16L * 1024 * 1024 * 1024 * 1024;

    public int MaximumConcurrentTransfers { get; init; } = 2;

    public long MaximumStagingBytes { get; init; } = 128L * 1024 * 1024 * 1024;

    public long MinimumFreeBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    public int IdleTimeoutSeconds { get; init; } = 60;

    public int OverallTimeoutSeconds { get; init; } = 3600;

    public int ValidationTimeoutSeconds { get; init; } = 180;

    public string BubblewrapPath { get; init; } = "/usr/bin/bwrap";

    public string PrlimitPath { get; init; } = "/usr/bin/prlimit";

    public string QemuImgPath { get; init; } = "/usr/bin/qemu-img";

    public int SandboxUid { get; init; } = 65534;

    public int SandboxGid { get; init; } = 65534;

    public long SandboxMemoryBytes { get; init; } = 1024L * 1024 * 1024;

    public int SandboxProcessLimit { get; init; } = 32;

    public int SandboxCpuSeconds { get; init; } = 120;

    public int MaximumToolOutputBytes { get; init; } = 1024 * 1024;

    internal void Validate()
    {
        if (!Path.IsPathFullyQualified(ImageDirectory)
            || MaximumPhysicalBytes is < 104 or > 64L * 1024 * 1024 * 1024
            || MaximumVirtualBytes is < 512 or > 16L * 1024 * 1024 * 1024 * 1024
            || MaximumConcurrentTransfers is < 1 or > 2
            || MaximumStagingBytes < MaximumPhysicalBytes || MaximumStagingBytes > (128L * 1024 * 1024 * 1024)
            || MinimumFreeBytes is < 2L * 1024 * 1024 * 1024 or > 1024L * 1024 * 1024 * 1024
            || IdleTimeoutSeconds is < 1 or > 60 || OverallTimeoutSeconds is < 1 or > 3600
            || ValidationTimeoutSeconds is < 1 or > 180 || ValidationTimeoutSeconds > OverallTimeoutSeconds
            || SandboxUid is < 1 or > 2147483646 || SandboxGid is < 1 or > 2147483646
            || SandboxMemoryBytes is < 64L * 1024 * 1024 or > 1024L * 1024 * 1024
            || SandboxProcessLimit is < 1 or > 32 || SandboxCpuSeconds is < 1 or > 120
            || MaximumToolOutputBytes is < 4096 or > 1024 * 1024
            || !Path.IsPathFullyQualified(BubblewrapPath) || !Path.IsPathFullyQualified(PrlimitPath) || !Path.IsPathFullyQualified(QemuImgPath))
        {
            throw new InvalidOperationException("The image transfer configuration is outside its safety bounds.");
        }
    }
}
