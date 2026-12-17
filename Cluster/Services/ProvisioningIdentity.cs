using System.Text.RegularExpressions;

namespace Cluster.Services;

public sealed record ProvisioningIdentity(
    string CreationId,
    string PlannedUuid,
    string ExpectedAgentId,
    string RequestFingerprint,
    string ImageVersionId,
    string ImageSha256,
    string IpBindingId,
    uint Attempt = 1)
{
    private static readonly Regex _safeId = new("^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$", RegexOptions.CultureInvariant);
    private static readonly Regex _sha256 = new("^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant);

    public ProvisioningIdentity Validate(bool requireImage = true)
    {
        RequireId(CreationId, nameof(CreationId));
        RequireUuid(PlannedUuid, nameof(PlannedUuid));
        RequireUuid(ExpectedAgentId, nameof(ExpectedAgentId));
        if (ImageVersionId is null || ImageSha256 is null || IpBindingId is null)
        {
            throw new ArgumentException("Provisioning identity fields cannot be null.");
        }

        if (RequestFingerprint is null || !_sha256.IsMatch(RequestFingerprint))
        {
            throw new ArgumentException("The request fingerprint must be a SHA-256 digest.");
        }

        if (requireImage || ImageVersionId.Length != 0 || ImageSha256.Length != 0)
        {
            RequireId(ImageVersionId, nameof(ImageVersionId));
            if (!_sha256.IsMatch(ImageSha256))
            {
                throw new ArgumentException("The image digest must be a SHA-256 digest.");
            }
        }

        if (IpBindingId.Length != 0)
        {
            RequireId(IpBindingId, nameof(IpBindingId));
        }

        if (requireImage && Attempt == 0)
        {
            throw new ArgumentException("The creation attempt must be positive.");
        }

        return this with
        {
            PlannedUuid = Guid.Parse(PlannedUuid).ToString("D"),
            ExpectedAgentId = Guid.Parse(ExpectedAgentId).ToString("D"),
            RequestFingerprint = RequestFingerprint.ToLowerInvariant(),
            ImageSha256 = ImageSha256.ToLowerInvariant(),
        };
    }

    public static void RequireId(string value, string parameterName)
    {
        if (value is null || !_safeId.IsMatch(value))
        {
            throw new ArgumentException("A bounded, nonempty identifier is required.", parameterName);
        }
    }

    public static void RequireUuid(string value, string parameterName)
    {
        if (!Guid.TryParseExact(value, "D", out Guid uuid) || uuid == Guid.Empty)
        {
            throw new ArgumentException("A nonempty canonical UUID is required.", parameterName);
        }
    }
}

public enum ProvisioningReceiptState
{
    Received,
    Executing,
    Created,
    Unknown,
    Failed,
    Terminated,
    Deleting,
    Deleted,
}

// Safe evidence only: neither Cloud-init content nor credentials are persisted here.
public sealed record ProvisioningReceipt(
    string CreationId,
    string Uuid,
    string Name,
    string Fingerprint,
    string AgentId,
    ProvisioningReceiptState State,
    bool CanRelease,
    uint Attempt,
    string? Error = null,
    string? DeleteId = null,
    long Revision = 1,
    string ImageVersionId = "",
    string ImageSha256 = "",
    string IpBindingId = "");

public sealed record ProvisioningDomainEvidence(
    ProvisioningReceipt Receipt,
    VirshVirtualMachine? VirtualMachine = null,
    bool ManagedDomainVerified = false,
    bool CreationMarkerVerified = false,
    string Mac = "",
    string Bridge = "",
    string Address = "");
