namespace Cluster.Models.Options;

public sealed class ProvisioningOptions
{
    public const string SectionName = "Provisioning";

    // Explicit opt-in permits configuration-only adoption and preview-confirmed full adoption.
    public bool AllowExistingVirtualMachineAdoption { get; init; }

    // Requests accept only qcow2 file names within this directory.
    public string BaseImageDirectory { get; init; } = "/var/lib/kvmcontrol/images";

    // Each managed guest owns a name-based subdirectory beneath this root.
    public string VirtualMachineDirectory { get; init; } = "/var/lib/kvmcontrol/virtual-machines";

    // Attached as read-only pflash.
    public string OvmfCodePath { get; init; } = "/usr/share/OVMF/OVMF_CODE.fd";

    // Copied to the guest's OVMF_VARS.fd rather than shared between guests.
    public string OvmfVarsTemplatePath { get; init; } = "/usr/share/OVMF/OVMF_VARS.fd";

    // MiB; clamped to 512-1048576.
    public ulong MaximumMemoryMiB { get; init; } = 262144;

    // Clamped to 1-256.
    public uint MaximumVirtualCpuCount { get; init; } = 64;

    // Clamped to 1-4096.
    public int MaximumVirtualMachines { get; init; } = 256;

    // Empty denies all provisioning requests.
    public string[] AllowedBridges { get; init; } = [];

    // Allowed Open vSwitch bridges need libvirt's Open vSwitch virtualport metadata.
    public string[] OpenVSwitchBridges { get; init; } = [];

    // Optional read-only rescue ISO path used when entering rescue mode.
    public string? RescueIsoPath { get; init; }
}
