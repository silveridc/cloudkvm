namespace Cluster.Images;

public enum ImageTransferState
{
    Receiving,
    Validating,
    Validated,
    Publishing,
    Ready,
    Unknown,
    Failed,
}

public sealed record ImageUploadMetadata(
    string UploadId,
    string VersionId,
    string ExpectedAgentId,
    long PhysicalSizeBytes,
    string Sha256,
    string AttemptId = "",
    long? VirtualSizeBytes = null);

// Unknown retains its reservation and cannot resume an interrupted stream or validation.
public sealed record ImageTransferReceipt(
    string UploadId,
    string VersionId,
    string AgentId,
    string Fingerprint,
    ImageTransferState State,
    string FileName,
    long PhysicalSizeBytes,
    long? VirtualSizeBytes,
    string Sha256,
    long BytesWritten,
    string FileIdentity,
    bool PublicationIntent,
    bool ExistingFile,
    long ReservedBytes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision = 0,
    string AttemptId = "",
    string ValidationVersion = "");
