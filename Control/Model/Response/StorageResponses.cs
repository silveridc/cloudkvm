namespace Control.Model.Response;

public sealed record StoragePoolResponse(
    string Name,
    string Kind,
    string Path,
    IReadOnlyList<string> Contents,
    ulong? TotalBytes,
    ulong? AvailableBytes,
    bool Available);

public sealed record IsoImageResponse(
    string FileName,
    long SizeBytes,
    DateTimeOffset ModifiedAt);

public sealed record IsoLibraryResponse(
    string Directory,
    IReadOnlyList<IsoImageResponse> Images);

public sealed record VmMediaResponse(
    string Name,
    string Uuid,
    string TargetDevice,
    string MountedIsoFileName,
    bool PersistentApplied,
    bool LiveApplied);

public sealed record VmDataDiskResponse(
    string TargetDevice,
    string DiskId,
    string FileName,
    ulong VirtualSizeBytes,
    ulong PhysicalSizeBytes,
    string Format,
    bool Managed,
    bool CanResize);
