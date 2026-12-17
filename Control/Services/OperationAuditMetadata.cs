using Control.Model;
using Control.Security;
using System.Text.Json;

namespace Control.Services;

internal static class OperationAuditMetadata
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    public static string? Permission(string type)
    {
        return type switch
        {
            "vm.create" or "vm.provision" => "vm.create",
            "vm.power" => "vm.power",
            "vm.delete" => "vm.delete",
            "vm.adopt" => "vm.adopt",
            "network.bridge.create" => "network.bridge.create",
            "network.bridge.delete" => "network.bridge.delete",
            "network.nat.create" => "network.nat.create",
            "network.nat.delete" => "network.nat.delete",
            "images.upload" => "images.upload",
            _ => null,
        };
    }

    public static string Target(string? node, string? name)
    {
        string value = string.IsNullOrWhiteSpace(name) ? node ?? "unknown" : $"{node}/{name}";
        return value.Length > 256 ? value[..256] : value;
    }

    public static string Correlation(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? Guid.NewGuid().ToString("N") : value.Length > 128 ? value[..128] : value;
    }

    public static AuditEntry Entry(ControlOperation operation, string outcome)
    {
        string changes = JsonSerializer.Serialize(new OperationAuditPayload(operation.Type, operation.Status.ToString().ToLowerInvariant()), Json);
        return new AuditEntry(
            operation.Actor?.Id ?? "system",
            operation.Actor?.UserName ?? "system",
            operation.Type,
            operation.Target,
            outcome,
            operation.Node,
            operation.Id,
            operation.CorrelationId,
            changes);
    }

    public static string EventKey(ControlOperation operation, string phase)
    {
        // Deterministic operation IDs can be reused after retention; the owner and creation time identify this execution.
        return $"operation:{operation.Id}:{operation.OwnerId}:{operation.CreatedAt.UtcTicks}:{phase}";
    }

    private sealed record OperationAuditPayload(string Type, string Status);
}
