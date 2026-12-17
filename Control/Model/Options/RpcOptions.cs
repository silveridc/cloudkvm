namespace Control.Model.Options;

public sealed class RpcOptions
{
    // Sent in authorization Bearer header; an empty value makes the node unavailable.
    public string Token { get; set; } = string.Empty;
}
