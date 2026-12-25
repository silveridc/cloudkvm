namespace Cluster.Models.Options;

public sealed class PassthroughOptions
{
    public const string SectionName = "Passthrough";

    public bool Enabled { get; init; }

    // vGPU/MDEV passthrough is intentionally excluded by product scope.
    public string[] AllowedPciClasses { get; init; } = [];
}
