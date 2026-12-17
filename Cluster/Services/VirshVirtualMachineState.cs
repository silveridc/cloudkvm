namespace Cluster.Services;

public enum VirshVirtualMachineState
{
    // Unrecognized virsh state strings map here.
    Unspecified,

    Running,

    // Waiting for I/O or resources without consuming CPU.
    Blocked,

    Paused,

    // Shutdown in progress; Shutoff means the domain is no longer running.
    Shutdown,

    Shutoff,

    Crashed,

    PowerManagementSuspended,
}
