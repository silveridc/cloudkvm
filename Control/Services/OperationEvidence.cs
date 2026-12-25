using Control.Data.Context;
using Control.Data.Entity;
using Control.Images;
using Control.Model;
using Control.Security;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Control.Services;

// Every projection starts from the authenticated request's node and object grants.
// Never load request ciphertext, evidence payloads or the global pending-intent page.
internal sealed class OperationEvidence(ControlDatabase? database, AdminActor? actor, string node)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _node = node.ToLowerInvariant();
    private readonly Dictionary<string, string> _links = [];

    public string? IntentId(ControlOperation operation)
    {
        return _links.GetValueOrDefault(operation.Id);
    }

    public bool Visible(ControlOperation operation)
    {
        return operation.Node.Equals(node, StringComparison.OrdinalIgnoreCase) && operation.Type != "images.upload"
            && (operation.Type != "vm.provision" || IntentId(operation) is not null);
    }

    // Cached results may be JsonElements from an older deployment. Only return known DTOs.
    public object? Result(ControlOperation operation)
    {
        if (operation.Status != OperationStatus.Succeeded || operation.Result is null || actor is null)
        {
            return null;
        }

        try
        {
            JsonElement value = operation.Result is JsonElement cached ? cached : JsonSerializer.SerializeToElement(operation.Result, _json);
            return operation.Type switch
            {
                "vm.create" or "vm.provision" or "vm.adopt" or "vm.power" or "vm.reinstall" or "vm.restore" or "vm.clone" or "vm.backup.restore" when actor.Can("vm.read", node)
                    && value.Deserialize<VirtualMachineResponse>(_json) is { Name: not null, Uuid: not null } vm => vm with { Metrics = null, Metadata = null, PrimaryIp = null },
                "vm.template" when actor.Can("vm.read", node) => value.Deserialize<VmTemplateResponse>(_json),
                "vm.delete" or "vm.snapshot.delete" or "vm.backup.delete" or "vm.disk.detach" when actor.Can("vm.read", node) && value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("deleted", out JsonElement deleted) && deleted.ValueKind == JsonValueKind.True => new DeletedResponse(),
                "vm.snapshot.create" or "vm.snapshot.revert" when actor.Can("vm.read", node) => value.Deserialize<VmSnapshotResponse>(_json),
                "vm.backup.create" when actor.Can("vm.read", node) => value.Deserialize<VmBackupResponse>(_json),
                "vm.iso.mount" or "vm.iso.eject" when actor.Can("vm.read", node) => value.Deserialize<VmMediaResponse>(_json),
                "vm.disk.attach" or "vm.disk.resize" when actor.Can("vm.read", node) => value.Deserialize<VmDataDiskResponse>(_json),
                "vm.migrate" when actor.Can("vm.read", node) => value.Deserialize<MigrationExecutionResponse>(_json),
                "vm.pci.attach" or "vm.pci.detach" or "vm.usb.attach" or "vm.usb.detach" when actor.Can("vm.read", node) => value.Deserialize<VmPassthroughResponse>(_json),
                "vm.rescue" when actor.Can("vm.read", node) => value.Deserialize<VmRescueStateResponse>(_json),
                "vm.recycle" when actor.Can("vm.read", node) => value.Deserialize<VmRecycleBinItemResponse>(_json),
                "vm.purge" when actor.Can("vm.read", node) => value.Deserialize<VmRecycleBinPurgeResponse>(_json),
                "network.bridge.create" when actor.Can("network.read", node) => value.Deserialize<BridgeResponse>(_json),
                "vm.power.batch" when actor.Can("vm.read", node) => value.Deserialize<VmPowerBatchResponse>(_json),
                "network.nat.create" when actor.Can("network.read", node) => value.Deserialize<NatRuleResponse>(_json),
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task AuthorizeAsync(IEnumerable<ControlOperation> operations, CancellationToken cancellationToken)
    {
        ControlOperation[] creations = operations.Where(item => item.Type == "vm.provision" && !_links.ContainsKey(item.Id)).ToArray();
        if (creations.Length == 0 || database is null || !CanReadCreations())
        {
            return;
        }

        // vm.provision uses the internal intent ID as its queue key. Do not expose the
        // key itself or associate by VM name. Attachment may still be in flight.
        string[] ids = creations.Select(item => item.IdempotencyKey).ToArray();
        await using ControlDbContext context = database.CreateContext();
        Dictionary<string, Link> links = await Creations(context).Where(row => ids.Contains(row.Id))
            .Select(row => new Link(row.Id, row.OperationId, row.ActorId, row.Fingerprint))
            .ToDictionaryAsync(row => row.Id, cancellationToken);
        foreach (ControlOperation operation in creations)
        {
            if (links.TryGetValue(operation.IdempotencyKey, out Link? link)
                && OperationCache.CreateReservationHash(_node, operation.Type, link.Id) == operation.Id
                && (link.OperationId is null || link.OperationId == operation.Id)
                && link.ActorId == operation.Actor?.Id && link.Fingerprint == operation.Fingerprint)
            {
                _links[operation.Id] = link.Id;
            }
        }
    }

    public async Task<string?> FindExpiredAsync(string operationId, CancellationToken cancellationToken)
    {
        if (database is null || !CanReadCreations() || operationId.Length != 64 || !operationId.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        await using ControlDbContext context = database.CreateContext();
        List<string> ids = await Creations(context).Where(row => row.OperationId == operationId)
            .Select(row => row.Id).Take(2).ToListAsync(cancellationToken);
        return ids.Count == 1 && OperationCache.CreateReservationHash(_node, "vm.provision", ids[0]) == operationId ? ids[0] : null;
    }

    public async Task<OperationPendingResponse> PendingAsync(string kind, string? after, int limit, CancellationToken cancellationToken)
    {
        if (database is null || actor?.Can("operation.read", node) != true)
        {
            return new OperationPendingResponse([], null);
        }

        await using ControlDbContext context = database.CreateContext();
        string cursor = after ?? string.Empty;
        List<Pending> rows;
        if (kind == "creation" && CanReadCreations())
        {
            rows = await Creations(context)
                .Where(row => row.Id.CompareTo(cursor) > 0 && (row.State == "reserved" || row.State == "provisioning" || row.State == "quarantined"))
                .OrderBy(row => row.Id).Take(limit + 1)
                .Select(row => new Pending(row.Id, row.VmName, row.State, row.Revision, row.UpdatedAt, row.OperationId))
                .ToListAsync(cancellationToken);
        }
        else if (kind == "upload" && actor.Can("images.upload", node) && (actor.AllImageVersions || actor.ImageVersionIds.Count > 0))
        {
            IQueryable<ImageUploadRow> uploads = context.ImageUploads.AsNoTracking()
                .Where(row => row.UploadId.CompareTo(cursor) > 0 && context.Nodes.Any(identity => identity.Id == row.NodeId && identity.Name.ToLower() == _node)
                    && (row.State == nameof(ImageUploadStatus.Receiving) || row.State == nameof(ImageUploadStatus.Validated)
                        || row.State == nameof(ImageUploadStatus.Publishing) || row.State == nameof(ImageUploadStatus.Unknown)));
            if (!actor.IsSuperAdministrator)
            {
                uploads = uploads.Where(row => row.ActorId == actor.Id);
            }

            if (!actor.AllImageVersions)
            {
                string[] versions = actor.ImageVersionIds.ToArray();
                uploads = uploads.Where(row => versions.Contains(row.VersionId));
            }

            rows = await uploads.OrderBy(row => row.UploadId).Take(limit + 1)
                .Select(row => new Pending(row.UploadId, row.VersionId, row.State, row.Revision, row.UpdatedAt, null))
                .ToListAsync(cancellationToken);
        }
        else
        {
            return new OperationPendingResponse([], null);
        }

        OperationPendingItem[] items = rows.Take(limit).Select(row => new OperationPendingItem(
            row.Id, row.Target, row.State.ToLowerInvariant(), row.Revision, DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc), row.OperationId)).ToArray();
        return new OperationPendingResponse(items, rows.Count > limit ? items[^1].Id : null);
    }

    private bool CanReadCreations()
    {
        return actor?.Can("operation.read", node) == true && actor.Can("vm.read", node) && actor.Can("images.read", node)
            && (actor.AllImageVersions || actor.ImageVersionIds.Count > 0);
    }

    private IQueryable<CreationIntentRow> Creations(ControlDbContext context)
    {
        ArgumentNullException.ThrowIfNull(actor);
        IQueryable<CreationIntentRow> query = context.CreationIntents.AsNoTracking()
            .Where(row => row.Action == "vm.create" && row.NodeName.ToLower() == _node
                && context.Nodes.Any(identity => identity.Id == row.NodeId && identity.Name.ToLower() == _node));
        if (!actor.IsSuperAdministrator)
        {
            query = query.Where(row => row.ActorId == actor.Id && row.UnmanagedAddress == null);
        }

        if (!actor.AllImageVersions)
        {
            string[] versions = actor.ImageVersionIds.ToArray();
            query = query.Where(row => versions.Contains(row.ImageVersionId));
        }

        if (!actor.Can("ipam.read", node) || (!actor.AllIpPools && actor.IpPoolIds.Count == 0))
        {
            return query.Where(row => row.BindingId == null && row.NetworkJson == null);
        }

        IQueryable<IpamBindingRow> bindings = context.IpamBindings.AsNoTracking();
        if (!actor.AllIpPools)
        {
            string[] pools = actor.IpPoolIds.ToArray();
            bindings = bindings.Where(binding => pools.Contains(binding.PoolId));
        }

        return query.Where(row => (row.BindingId == null && row.NetworkJson == null)
            || (row.NetworkJson != null && bindings.Any(binding => binding.IntentId == row.Id && binding.Id == row.BindingId)));
    }

    private sealed record Link(string Id, string? OperationId, string ActorId, string Fingerprint);

    private sealed record Pending(string Id, string Target, string State, long Revision, DateTime UpdatedAt, string? OperationId);
}
