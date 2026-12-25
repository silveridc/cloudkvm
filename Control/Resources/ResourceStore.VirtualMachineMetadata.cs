using Control.Data.Context;
using Control.Data.Entity;
using Control.Security;
using Microsoft.EntityFrameworkCore;

namespace Control.Resources;

public sealed partial class ResourceStore
{
    public async Task<IReadOnlyDictionary<string, VirtualMachineMetadata>> ReadVmMetadataAsync(string nodeId, IReadOnlyList<string> uuids, CancellationToken cancellationToken = default)
    {
        string id = ValidateNodeId(nodeId);
        string[] identities = uuids.Select(uuid => ValidateIdentityUuid(uuid, "Virtual machine identity")).Distinct(StringComparer.Ordinal).ToArray();
        Dictionary<string, VirtualMachineMetadata> result = new(StringComparer.OrdinalIgnoreCase);
        if (identities.Length == 0)
        {
            return result;
        }

        await using ControlDbContext context = database.CreateContext();

        // Batching bounds generated IN clauses for large host inventories.
        foreach (string[] batch in identities.Chunk(1024))
        {
            List<VmMetadataRow> rows = await context.VmMetadata.AsNoTracking()
                .Where(row => row.NodeId == id && batch.Contains(row.VmUuid))
                .ToListAsync(cancellationToken);
            foreach (VmMetadataRow row in rows)
            {
                result.Add(row.VmUuid, ToVmMetadata(row));
            }
        }

        return result;
    }

    public async Task<VirtualMachineMetadata> SaveVmMetadataAsync(string nodeId, string nodeName, string uuid, VirtualMachineMetadataInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        string id = ValidateNodeId(nodeId);
        string expectedId = ValidateNodeId(input.NodeId);
        string name = ValidateNodeName(nodeName);
        string vmUuid = ValidateIdentityUuid(uuid, "Virtual machine identity");
        string expectedUuid = ValidateIdentityUuid(input.Uuid, "Virtual machine identity");
        if (id != expectedId || vmUuid != expectedUuid)
        {
            throw Conflict("Node or virtual machine identity changed. Reload before editing notes.");
        }

        string displayName = MetadataText(input.DisplayName, 100, false);
        string notes = MetadataText(input.Notes, 1000, true);
        return await MutateAsync(
            async context =>
            {
                // The RPC has already completed; verify the directory identity only after returning from the host.
                NodeResource? node = await FindNodeByIdAsync(context, id, cancellationToken);
                if (node is null || node.Name != name)
                {
                    throw Conflict("Node directory identity changed. Reload before editing notes.");
                }

                VmMetadataRow? beforeRow = await context.VmMetadata.AsNoTracking()
                    .SingleOrDefaultAsync(row => row.NodeId == id && row.VmUuid == vmUuid, cancellationToken);
                VirtualMachineMetadata? before = beforeRow is null ? null : ToVmMetadata(beforeRow);
                if (before is null)
                {
                    if (input.Revision != 0)
                    {
                        throw Conflict("Virtual machine metadata revision changed. Reload and try again.");
                    }
                }
                else
                {
                    Revision(input.Revision, before.Revision);
                }

                DateTime now = DateTime.UtcNow;
                VirtualMachineMetadata after = new(displayName, notes, (before?.Revision ?? 0) + 1);
                if (before is null)
                {
                    context.VmMetadata.Add(new VmMetadataRow
                    {
                        NodeId = id,
                        VmUuid = vmUuid,
                        DisplayName = displayName,
                        Notes = notes,
                        Revision = 1,
                        CreatedAt = now,
                        UpdatedAt = now,
                    });
                }
                else
                {
                    int changed = await context.VmMetadata
                        .Where(row => row.NodeId == id && row.VmUuid == vmUuid && row.Revision == input.Revision)
                        .ExecuteUpdateAsync(
                            update => update.SetProperty(row => row.DisplayName, displayName)
                                .SetProperty(row => row.Notes, notes)
                                .SetProperty(row => row.Revision, row => row.Revision + 1)
                                .SetProperty(row => row.UpdatedAt, now),
                            cancellationToken);
                    if (changed != 1)
                    {
                        throw Conflict("Virtual machine metadata revision changed. Reload and try again.");
                    }
                }

                // Keep empty metadata rows so revision-zero writers cannot recreate older values.
                await AuditAsync(context, actor, "vm.metadata.update", $"{id}/{vmUuid}", correlation, before, after, cancellationToken, name);
                return after;
            },
            cancellationToken);
    }

    private static VirtualMachineMetadata ToVmMetadata(VmMetadataRow row)
    {
        return new(row.DisplayName, row.Notes, row.Revision);
    }

    private static string MetadataText(string? value, int limit, bool multiline)
    {
        string result = value ?? string.Empty;
        if (multiline)
        {
            result = result.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        }

        if (result.Length > limit || result.Any(character => char.IsControl(character) && (!multiline || character is not ('\n' or '\t'))))
        {
            throw Invalid($"Virtual machine {(multiline ? "notes" : "display name")} must not exceed {limit} characters and must not contain unsupported control characters.");
        }

        return result.Trim();
    }
}
