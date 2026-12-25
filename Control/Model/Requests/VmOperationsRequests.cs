using System.Text.Json.Serialization;

namespace Control.Model.Requests;

public sealed record VmPolicyUpdateInput(
    [property: JsonRequired] string ExpectedUuid,
    [property: JsonRequired] string Revision,
    [property: JsonRequired] bool DeleteProtection,
    [property: JsonRequired] bool AutoStart,
    [property: JsonRequired] int StartupOrder,
    [property: JsonRequired] int StartupDelaySeconds,
    [property: JsonRequired] int ShutdownTimeoutSeconds);

public sealed record VmPowerTargetInput(string Name, string Uuid);

public sealed record VmPowerBatchInput(string Action, IReadOnlyList<VmPowerTargetInput> Targets);
