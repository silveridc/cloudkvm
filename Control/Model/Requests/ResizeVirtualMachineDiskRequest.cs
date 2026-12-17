namespace Control.Model.Requests;

// The target size is in GiB; shrinking is not supported.
public sealed record ResizeVirtualMachineDiskRequest(ulong SizeGiB);
