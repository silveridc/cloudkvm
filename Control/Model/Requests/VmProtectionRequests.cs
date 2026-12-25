namespace Control.Model.Requests;

public sealed record CreateVmSnapshotRequest(
    string ExpectedUuid,
    string SnapshotName,
    string? Description = null);

public sealed record VmSnapshotActionRequest(string ExpectedUuid);

public sealed record CreateVmBackupRequest(
    string ExpectedUuid,
    string? Description = null);

public sealed record RestoreVmBackupRequest(
    string ExpectedUuid,
    bool Force = false,
    bool Start = false);

public sealed record UpsertVmBackupPolicyRequest(
    string ExpectedUuid,
    bool Enabled,
    int IntervalHours = 24,
    int RetentionCount = 7,
    int RetentionDays = 30);
