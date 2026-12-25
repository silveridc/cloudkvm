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
            "vm.power" or "vm.power.batch" => "vm.power",
            "vm.delete" => "vm.delete",
            "vm.adopt" => "vm.adopt",
            "network.bridge.create" => "network.bridge.create",
            "network.bridge.delete" => "network.bridge.delete",
            "network.nat.create" => "network.nat.create",
            "network.nat.delete" => "network.nat.delete",
            "images.upload" => "images.upload",
            "vm.rescue" => "vm.rescue",
            "vm.reinstall" => "vm.reinstall",
            "vm.template" => "vm.configure",
            "vm.clone" => "vm.create",
            "vm.recycle" or "vm.restore" or "vm.purge" => "vm.delete",
            "vm.snapshot.create" or "vm.snapshot.revert" or "vm.snapshot.delete" => "vm.snapshot",
            "vm.backup.create" or "vm.backup.restore" or "vm.backup.delete" => "vm.backup",
            "vm.iso.mount" or "vm.iso.eject" => "iso.mount",
            "vm.disk.attach" or "vm.disk.resize" or "vm.disk.detach" => "storage.manage",
            "vm.migrate" => "vm.migrate",
            "vm.pci.attach" or "vm.pci.detach" or "vm.usb.attach" or "vm.usb.detach" => "passthrough.manage",
            _ => null,
        };
    }

    public static bool SupportsCancellation(string type)
    {
        // New workflows must opt in after reviewing any durable business reservations.
        return type is "vm.create" or "vm.power" or "vm.power.batch" or "vm.delete" or "vm.adopt"
            or "vm.rescue" or "vm.reinstall" or "vm.template" or "vm.clone" or "vm.recycle" or "vm.restore" or "vm.purge"
            or "vm.snapshot.create" or "vm.snapshot.revert" or "vm.snapshot.delete"
            or "vm.backup.create" or "vm.backup.restore" or "vm.backup.delete"
            or "vm.iso.mount" or "vm.iso.eject"
            or "vm.disk.attach" or "vm.disk.resize" or "vm.disk.detach"
            or "vm.migrate" or "vm.pci.attach" or "vm.pci.detach" or "vm.usb.attach" or "vm.usb.detach"
            or "network.bridge.create" or "network.bridge.delete" or "network.nat.create" or "network.nat.delete";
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
