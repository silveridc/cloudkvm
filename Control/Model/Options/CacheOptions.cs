namespace Control.Model.Options;

public sealed class CacheOptions
{
    public const string SectionName = "Cache";

    // Separates cache keys across deployments.
    public string InstanceName { get; set; } = "KvmControl";

    // Clamped to 168-720 hours when used.
    public int OperationRetentionHours { get; set; } = 24;

    // One-use tickets; clamped to 1-30 minutes when used.
    public int VncTicketLifetimeMinutes { get; set; } = 5;
}
