namespace Cluster.Models.Options;

public sealed class MigrationOptions
{
    public const string SectionName = "Migration";

    public bool Enabled { get; init; }

    public string[] AllowedTargetPrefixes { get; init; } = ["qemu+ssh://", "qemu+tls://"];
}
