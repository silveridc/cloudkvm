namespace Control.Model.Requests;

public sealed record MountVmIsoRequest(
    string ExpectedUuid,
    string IsoFileName,
    bool ApplyLive = false);

public sealed record CreateDataDiskRequest(
    string ExpectedUuid,
    ulong SizeGiB,
    string? DiskId = null);

public sealed record ResizeDataDiskRequest(
    string ExpectedUuid,
    ulong SizeGiB);
