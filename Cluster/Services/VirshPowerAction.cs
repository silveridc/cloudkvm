namespace Cluster.Services;

public enum VirshPowerAction
{
    Start,

    Shutdown,

    Reboot,

    // Immediate power-off without a graceful guest shutdown.
    ForceOff,

    // Hard reset without a graceful guest reboot.
    Reset,

    Pause,

    Resume,
}
