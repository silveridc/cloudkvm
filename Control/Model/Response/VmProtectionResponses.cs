namespace Control.Model.Response;

public sealed record VmSnapshotResponse(
    string Name,
    string Description,
    string State,
    DateTimeOffset CreatedAt,
    bool IsCurrent,
    string ParentName);

public sealed record VmBackupResponse(
    string BackupId,
    string VmName,
    string VmUuid,
    string Description,
    string State,
    long SizeBytes,
    string DiskSha256,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    string OwnershipKind,
    string? PolicyId,
    string ActorName);

public sealed record VmBackupPolicyResponse(
    string Id,
    string NodeId,
    string NodeName,
    string VmUuid,
    string VmName,
    bool Enabled,
    int IntervalHours,
    int RetentionCount,
    int RetentionDays,
    DateTimeOffset NextRunAt,
    DateTimeOffset? LastRunAt,
    string? LastStatus,
    long Revision,
    DateTimeOffset UpdatedAt);
