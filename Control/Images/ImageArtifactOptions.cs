using System.ComponentModel.DataAnnotations;

namespace Control.Images;

public sealed class ImageArtifactOptions
{
    public const string SectionName = "ImageArtifacts";

    [Range(1, 1099511627776)]
    public long MaximumUploadBytes { get; set; } = 64L * 1024 * 1024 * 1024;

    [Range(1, 281474976710656)]
    public long MaximumVirtualSizeBytes { get; set; } = 16L * 1024 * 1024 * 1024 * 1024;

    [Range(1, 16)]
    public int MaximumConcurrentUploadsPerActor { get; set; } = 1;

    [Range(1, 32)]
    public int MaximumConcurrentUploadsPerNode { get; set; } = 2;

    [Range(1, 2199023255552)]
    public long MaximumReservedBytesPerNode { get; set; } = 128L * 1024 * 1024 * 1024;

    [Range(1, 3600)]
    public int IdleTimeoutSeconds { get; set; } = 60;

    [Range(60, 86400)]
    public int TotalTimeoutSeconds { get; set; } = 3600;
}
