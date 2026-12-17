namespace Control.Model.Response;

// File is a display name, never an absolute host path; SizeGiB is in GiB.
public sealed record VirtualMachineSystemDiskResponse(string File, ulong SizeGiB, string Target = "vda", bool CanResize = true, string ResizeReason = "", bool Adopted = false, bool FullAdopted = false);
