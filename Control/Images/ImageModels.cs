namespace Control.Images;

public enum ImageVersionStatus
{
    Registered,
    Ready,
}

public enum ImageReplicaStatus
{
    Unknown,
    Ready,
}

public enum ImageUploadStatus
{
    Pending,
    Receiving,
    Validated,
    Publishing,
    Ready,
    Cancelled,
    Failed,
    Unknown,
}

public sealed record ImageVersion(
    string VersionId,
    string Name,
    string OsFamily,
    string Architecture,
    string Sha256,
    long SizeBytes,
    long VirtualSizeBytes,
    string FileName,
    ImageVersionStatus Status,
    bool Enabled,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ImageNodeReplica(
    string VersionId,
    string NodeId,
    string Node,
    string AgentId,
    string FileName,
    string Sha256,
    long SizeBytes,
    long VirtualSizeBytes,
    ImageReplicaStatus Status,
    string FileIdentity,
    string ValidationVersion,
    long Revision,
    DateTimeOffset ObservedAt);

public sealed record ImageUploadIntent(
    string UploadId,
    string AttemptId,
    string VersionId,
    string NodeId,
    string Node,
    string AgentId,
    string ActorId,
    string Sha256,
    long SizeBytes,
    long VirtualSizeBytes,
    ImageUploadStatus Status,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public string? ExistingFileName { get; init; }
}

public sealed record ImageVersionInput(string Name, string OsFamily, string Architecture, string Sha256, long SizeBytes, long VirtualSizeBytes, bool Enabled = true);

public sealed record ImageVersionStateInput(bool Enabled, long Revision);

public sealed record ImageUploadInput(string VersionId, string Node, long VersionRevision);

public sealed record ImageExistingRegistrationInput(string VersionId, string Node, long VersionRevision, string FileName);

public sealed record ImagePathRegistrationInput(string Node, string Path, string? Name = null, string? OsFamily = null, string? Architecture = null, string? VersionId = null, long? VersionRevision = null);

public sealed record ImageRevisionInput(long Revision);

// Only authenticated node replies may supply evidence; no management JSON endpoint accepts this record.
public sealed record ImageReplicaEvidence(
    string UploadId,
    string AttemptId,
    string VersionId,
    string AgentId,
    string FileName,
    string Sha256,
    long SizeBytes,
    long VirtualSizeBytes,
    string FileIdentity,
    string ValidationVersion);

public sealed record ImageTerminalEvidence(string UploadId, string AttemptId, string VersionId, string AgentId, string Sha256, long SizeBytes, bool PublicationIntent, long ReservedBytes);

public sealed record ImageCreationSource(
    string VersionId,
    string FileName,
    string Sha256,
    string AgentId,
    string NodeId,
    string FileIdentity,
    long SizeBytes,
    long VirtualSizeBytes,
    string Architecture,
    long VersionRevision,
    long ReplicaRevision);
