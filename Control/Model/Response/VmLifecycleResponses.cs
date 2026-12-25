namespace Control.Model.Response;

public sealed record VmCredentialsResetResponse(
    string Name,
    string Uuid,
    string GuestAgent,
    bool PasswordApplied,
    bool SshKeysApplied);

public sealed record VmRescueStateResponse(
    string Name,
    string Uuid,
    bool Enabled,
    string IsoPath,
    bool Rebooted);

public sealed record VmRecycleBinItemResponse(
    string Id,
    string NodeId,
    string NodeName,
    string VmName,
    string VmUuid,
    string? PrimaryIp,
    string OwnershipKind,
    string State,
    int RetentionDays,
    DateTimeOffset RecycledAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RestoredAt,
    DateTimeOffset? PurgedAt,
    string ActorName,
    long Revision);

public sealed record VmRecycleBinPurgeResponse(
    string Id,
    string VmName,
    string VmUuid,
    bool StorageRemoved,
    bool IpReleased);

public sealed record VmTemplateResponse(
    string Name,
    string Uuid,
    bool IsTemplate,
    string MarkedAt);

public sealed record VmHardwareOptionsResponse(
    string Name,
    string Uuid,
    string Revision,
    IReadOnlyList<string> BootOrder,
    string MachineType,
    string Bios,
    string CpuMode,
    string CpuModel,
    bool IsTemplate,
    bool ConfigOnly);

public sealed record VmCloudInitResponse(
    string Name,
    string Uuid,
    string UserName,
    string Ipv4Address,
    string NetworkSha256);
