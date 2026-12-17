namespace Control.Model.Response;

public sealed record VirtualMachineAdoptionCandidateResponse(string Name, string Uuid, VirtualMachineState State, bool Persistent, bool Eligible, string Reason, bool ConfigOnly = false);

public sealed record VirtualMachineAdoptionCandidatesResponse(bool Enabled, IReadOnlyList<VirtualMachineAdoptionCandidateResponse> Candidates);

public sealed record VirtualMachineAdoptionStorageResponse(string Target, string File, string Kind, bool Managed, bool CanResize, string Reason);

public sealed record VirtualMachineAdoptionPreviewResponse(
    VirtualMachineAdoptionCandidateResponse Candidate,
    string ConfigurationFingerprint,
    uint PersistentVirtualCpuCount,
    ulong PersistentMemoryMiB,
    bool FullEligible = false,
    string FullReason = "",
    string StorageFingerprint = "",
    IReadOnlyList<VirtualMachineAdoptionStorageResponse>? Storage = null);
