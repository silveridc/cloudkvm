namespace Control.Model.Requests;

public sealed record ResetVmCredentialsRequest(
    string ExpectedUuid,
    string UserName,
    string? Password = null,
    IReadOnlyList<string>? SshAuthorizedKeys = null);

public sealed record SetVmRescueModeRequest(
    string ExpectedUuid,
    bool Enable,
    bool Reboot = true);

public sealed record ReinstallVmRequest(
    string ExpectedUuid,
    string ImageVersionId,
    string? BaseImage,
    CloudInitRequest CloudInit,
    bool Force = false,
    bool Start = true,
    bool ResetNvram = false);

public sealed record RecycleVmRequest(
    string ExpectedUuid,
    bool Force = false,
    int? RetentionDays = null);

public sealed record RestoreRecycledVmRequest(
    bool Start = false);

public sealed record ConvertVmToTemplateRequest(
    string ExpectedUuid);

public sealed record CloneVmRequest(
    string SourceExpectedUuid,
    string TargetName,
    bool Linked,
    string BridgeName,
    string MacAddress,
    ulong MemoryMiB,
    uint VirtualCpuCount,
    CloudInitRequest CloudInit,
    bool Start = false);

public sealed record UpdateVmHardwareOptionsRequest(
    string ExpectedUuid,
    string ExpectedRevision,
    IReadOnlyList<string>? BootOrder = null,
    string? MachineType = null,
    string? Bios = null,
    string? CpuMode = null,
    string? CpuModel = null);

public sealed record UpdateVmCloudInitRequest(
    string ExpectedUuid,
    CloudInitRequest CloudInit);
