namespace Control.Model.Requests;

public sealed record CreateBridgeRequest(string Name, string Type, IReadOnlyList<string>? Ports);
