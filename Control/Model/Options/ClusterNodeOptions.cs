namespace Control.Model.Options;

public sealed class ClusterNodeOptions
{
    // Must be an absolute HTTPS URI.
    public string Address { get; set; } = string.Empty;

    public bool AllowSelfSignedCertificate { get; set; }

    public RpcOptions Rpc { get; set; } = new();
}
