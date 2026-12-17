namespace Control.Model.Response;

public enum VirtualMachineState
{
    Unspecified,

    Running,

    // Waiting for I/O.
    Blocked,

    // CPU execution is paused; memory is retained.
    Paused,

    // Shutdown is in progress; Shutoff means the VM is no longer running.
    Shutdown,

    Shutoff,

    Crashed,

    // Suspended by power management, such as S3.
    PowerManagementSuspended,
}
