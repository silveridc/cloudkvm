namespace Control.Model.Requests;

public sealed record DeleteVirtualMachineRequest(bool Force, bool DeleteStorage = true);
