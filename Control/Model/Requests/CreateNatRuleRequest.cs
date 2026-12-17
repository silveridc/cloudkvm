namespace Control.Model.Requests;

public sealed record CreateNatRuleRequest(
    string Protocol,
    string ListenAddress,
    ushort ListenPort,
    string TargetAddress,
    ushort TargetPort);
