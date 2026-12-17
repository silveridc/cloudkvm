namespace Control.Model.Response;

public sealed record ClusterHostStatusResponse(
    string Node,
    string HostName,
    string LibvirtUri,
    string HypervisorType,
    string HypervisorVersion)
{
    // Last background sample, or null before the first sample; never collected on demand.
    public ClusterHostMetricsResponse? Metrics { get; init; }
}
