using System.ComponentModel.DataAnnotations;

namespace Cluster.Models.Options;

public sealed class RpcOptions
{
    public const string SectionName = "Rpc";

    // Shared token supplied by Control in the RPC request headers.
    [Required]
    public string Token { get; init; } = string.Empty;
}
