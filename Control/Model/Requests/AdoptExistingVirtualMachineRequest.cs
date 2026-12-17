namespace Control.Model.Requests;

public sealed record AdoptExistingVirtualMachineRequest(string? Uuid, string? ConfigurationFingerprint, bool Full = false, string? StorageFingerprint = null);
