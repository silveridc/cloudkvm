namespace Control.Model.Requests;

public sealed record CreateVirtualMachineRequest(
    string Name,
    ulong MemoryMiB,
    uint VirtualCpuCount,
    string BaseImage,
    string BridgeName,
    string MacAddress,
    CloudInitRequest CloudInit,
    bool Start)
{
    public string? ImageVersionId { get; init; }

    public string? IpPoolId { get; init; }

    public bool AllowUnmanagedStaticAddress { get; init; }
}
