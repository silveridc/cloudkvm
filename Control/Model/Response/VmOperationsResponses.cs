namespace Control.Model.Response;

public sealed record VmPolicyResponse(string Name, string Uuid, string Revision, bool DeleteProtection, bool AutoStart, int StartupOrder, int StartupDelaySeconds, int ShutdownTimeoutSeconds);

public sealed record VmPowerResultResponse(string Name, string Uuid, string Status, string Message);

public sealed record VmPowerBatchResponse(string Action, IReadOnlyList<VmPowerResultResponse> Results);
