using System.Text.Json.Serialization;

namespace Control.Model.Response;

public sealed record VmNetworkInterfaceResponse(string Name, string Mac, IReadOnlyList<string> Addresses);

public sealed record VmNetworkResponse(
    string Uuid,
    string Mac,
    string Bridge,
    string Source,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Address,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Gateway,
    IReadOnlyList<string> DnsServers,
    string GuestAgent,
    IReadOnlyList<VmNetworkInterfaceResponse> Interfaces,
    DateTimeOffset ObservedAt);
