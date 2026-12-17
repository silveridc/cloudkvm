namespace Control.Model.Requests;

// Actions: start, shutdown, reboot, force-off.
public sealed record ChangeVirtualMachinePowerStateRequest(string Action);
