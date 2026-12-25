using Control.Data.Context;
using Control.Data.Entity;
using Control.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Control.Resources;

public sealed partial class ResourceStore(ControlDatabase database, IDataProtectionProvider protection, IOptions<ClustersOptions> configuredNodes)
{
    private static readonly Regex _nodeName = new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,62}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex _imageFile = new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,56}\\.qcow2\\z", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly IDataProtector _tokens = protection.CreateProtector("KvmControl.NodeRpcToken.v1");

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await database.MigrateAsync(cancellationToken);
        await MutateAsync(
            async context =>
            {
                bool imported = await context.ResourceSettings.AnyAsync(row => row.SettingKey == "configured-nodes-imported", cancellationToken);
                if (!imported)
                {
                    DateTime now = DateTime.UtcNow;
                    foreach ((string key, ClusterNodeOptions node) in configuredNodes.Value.Nodes)
                    {
                        string name = ValidateNodeName(key);
                        string address = ValidateAddress(node.Address);
                        string token = string.IsNullOrEmpty(node.Rpc.Token) ? string.Empty : _tokens.Protect(node.Rpc.Token);
                        if (await context.Nodes.AnyAsync(row => row.Name == name, cancellationToken))
                        {
                            continue;
                        }

                        context.Nodes.Add(new NodeRow
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Name = name,
                            DisplayName = name,
                            Address = address,
                            Enabled = true,
                            Maintenance = false,
                            AllowSelfSigned = node.AllowSelfSignedCertificate,
                            RpcTokenCipher = token,
                            Revision = 1,
                            CreatedAt = now,
                            UpdatedAt = now,
                        });
                    }

                    context.ResourceSettings.Add(new ResourceSettingRow { SettingKey = "configured-nodes-imported", SettingValue = "1" });
                }

                await context.SaveChangesAsync(cancellationToken);
                return true;
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<RegionResource>> RegionsAsync(CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        List<RegionRow> rows = await context.Regions.AsNoTracking().OrderBy(row => row.Name).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        return rows.Select(ToRegion).ToArray();
    }

    public async Task<RegionResource?> GetRegionAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64)
        {
            return null;
        }

        await using ControlDbContext context = database.CreateContext();
        RegionRow? row = await context.Regions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        return row is null ? null : ToRegion(row);
    }

    public async Task<IReadOnlyList<NodeGroupResource>> GroupsAsync(CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        List<NodeGroupRow> rows = await context.NodeGroups.AsNoTracking().OrderBy(row => row.Name).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        return rows.Select(ToGroup).ToArray();
    }

    public async Task<NodeGroupResource?> GetGroupAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64)
        {
            return null;
        }

        await using ControlDbContext context = database.CreateContext();
        NodeGroupRow? row = await context.NodeGroups.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        return row is null ? null : ToGroup(row);
    }

    public async Task<IReadOnlyList<NodeResource>> NodesAsync(CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        List<NodeRow> rows = await context.Nodes.AsNoTracking().OrderBy(row => row.Name).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        Dictionary<string, string> agents = await context.NodeAgents.AsNoTracking().ToDictionaryAsync(row => row.NodeId, row => row.AgentId, cancellationToken);
        return rows.Select(row => ToNode(row, agents.GetValueOrDefault(row.Id))).ToArray();
    }

    public async Task<NodeResource?> GetNodeAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64)
        {
            return null;
        }

        await using ControlDbContext context = database.CreateContext();
        NodeRow? row = await context.Nodes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        string? agentId = await context.NodeAgents.AsNoTracking().Where(agent => agent.NodeId == row.Id).Select(agent => agent.AgentId).SingleOrDefaultAsync(cancellationToken);
        return ToNode(row, agentId);
    }

    public async Task<IReadOnlyList<ImageResource>> ImagesAsync(CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        List<ImageCatalogRow> rows = await context.ImageCatalog.AsNoTracking().OrderBy(row => row.Name).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        return rows.Select(ToImage).ToArray();
    }

    public async Task<ImageResource?> GetImageAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64)
        {
            return null;
        }

        await using ControlDbContext context = database.CreateContext();
        ImageCatalogRow? row = await context.ImageCatalog.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        return row is null ? null : ToImage(row);
    }

    public async Task<IReadOnlyList<NodeConnection>> ConnectionsAsync(CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        List<NodeRow> rows = await context.Nodes.AsNoTracking().Where(row => row.Enabled).OrderBy(row => row.Name).ToListAsync(cancellationToken);
        Dictionary<string, string> agents = await context.NodeAgents.AsNoTracking().ToDictionaryAsync(row => row.NodeId, row => row.AgentId, cancellationToken);
        return rows.Select(row => ToConnection(row, agents.GetValueOrDefault(row.Id))).ToArray();
    }

    public async Task<NodeConnection> ConnectionByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        NodeRow? row = await context.Nodes.AsNoTracking().SingleOrDefaultAsync(node => node.Id == id, cancellationToken);
        if (row is null)
        {
            throw Missing();
        }

        string? agentId = await context.NodeAgents.AsNoTracking().Where(agent => agent.NodeId == id).Select(agent => agent.AgentId).SingleOrDefaultAsync(cancellationToken);
        return ToConnection(row, agentId);
    }

    public async Task<RegionResource> SaveRegionAsync(string? id, RegionInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        string name = Text(input.Name, "Region name", 100);
        string description = OptionalText(input.Description, 1000);
        string key = id ?? Guid.NewGuid().ToString("N");
        return await MutateAsync(
            async context =>
            {
                RegionResource? before = null;
                if (id is not null)
                {
                    RegionRow? row = await context.Regions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
                    before = row is null ? throw Missing() : ToRegion(row);
                    Revision(input.Revision, before.Revision);
                }

                DateTime now = DateTime.UtcNow;
                RegionResource after = new(key, name, description, (before?.Revision ?? 0) + 1, before?.CreatedAt ?? Utc(now), Utc(now));
                if (before is null)
                {
                    context.Regions.Add(new RegionRow
                    {
                        Id = key,
                        Name = name,
                        NormalizedName = name.ToUpperInvariant(),
                        Description = description,
                        Revision = 1,
                        CreatedAt = now,
                        UpdatedAt = now,
                    });
                }
                else
                {
                    int changed = await context.Regions.Where(row => row.Id == id && row.Revision == input.Revision)
                        .ExecuteUpdateAsync(
                            update => update.SetProperty(row => row.Name, name)
                                .SetProperty(row => row.NormalizedName, name.ToUpperInvariant())
                                .SetProperty(row => row.Description, description)
                                .SetProperty(row => row.Revision, row => row.Revision + 1)
                                .SetProperty(row => row.UpdatedAt, now),
                            cancellationToken);
                    if (changed != 1)
                    {
                        throw Conflict("The resource was modified by another request. Refresh and try again.");
                    }
                }

                await AuditAsync(context, actor, id is null ? "region.create" : "region.update", key, correlation, before, after, cancellationToken);
                return after;
            },
            cancellationToken);
    }

    public async Task<NodeGroupResource> SaveGroupAsync(string? id, NodeGroupInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        string name = Text(input.Name, "Node group name", 100);
        string description = OptionalText(input.Description, 1000);
        string? regionId = OptionalId(input.RegionId);
        string key = id ?? Guid.NewGuid().ToString("N");
        return await MutateAsync(
            async context =>
            {
                if (regionId is not null && !await context.Regions.AnyAsync(row => row.Id == regionId, cancellationToken))
                {
                    throw Invalid("Region does not exist.");
                }

                NodeGroupResource? before = null;
                if (id is not null)
                {
                    NodeGroupRow? row = await context.NodeGroups.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
                    before = row is null ? throw Missing() : ToGroup(row);
                    Revision(input.Revision, before.Revision);
                    if (before.RegionId != regionId && await context.Nodes.AnyAsync(node => node.GroupId == id, cancellationToken))
                    {
                        throw Conflict("Node group already contains nodes; its region cannot be changed directly.");
                    }
                }

                DateTime now = DateTime.UtcNow;
                NodeGroupResource after = new(key, regionId, name, description, (before?.Revision ?? 0) + 1, before?.CreatedAt ?? Utc(now), Utc(now));
                if (before is null)
                {
                    context.NodeGroups.Add(new NodeGroupRow
                    {
                        Id = key,
                        RegionId = regionId,
                        Name = name,
                        NormalizedName = name.ToUpperInvariant(),
                        Description = description,
                        Revision = 1,
                        CreatedAt = now,
                        UpdatedAt = now,
                    });
                }
                else
                {
                    int changed = await context.NodeGroups.Where(row => row.Id == id && row.Revision == input.Revision)
                        .ExecuteUpdateAsync(
                            update => update.SetProperty(row => row.RegionId, regionId)
                                .SetProperty(row => row.Name, name)
                                .SetProperty(row => row.NormalizedName, name.ToUpperInvariant())
                                .SetProperty(row => row.Description, description)
                                .SetProperty(row => row.Revision, row => row.Revision + 1)
                                .SetProperty(row => row.UpdatedAt, now),
                            cancellationToken);
                    if (changed != 1)
                    {
                        throw Conflict("The resource was modified by another request. Refresh and try again.");
                    }
                }

                await AuditAsync(context, actor, id is null ? "node-group.create" : "node-group.update", key, correlation, before, after, cancellationToken);
                return after;
            },
            cancellationToken);
    }

    public async Task<NodeResource> SaveNodeAsync(string? id, NodeInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        string? name = id is null ? ValidateNodeName(input.Name) : null;
        string displayName = Text(input.DisplayName, "Display name", 100);
        string address = ValidateAddress(input.Address);
        string? regionId = OptionalId(input.RegionId);
        string? groupId = OptionalId(input.GroupId);
        string? token = string.IsNullOrWhiteSpace(input.RpcToken) ? null : input.RpcToken;
        if (token?.Length > 4096 || token?.Any(character => character < ' ' || character > '~') == true)
        {
            throw Invalid("RPC token must contain printable ASCII characters and be at most 4096 characters.");
        }

        if (id is null && token is null)
        {
            throw Invalid("An RPC token is required when creating a node.");
        }

        string key = id ?? Guid.NewGuid().ToString("N");
        return await MutateAsync(
            async context =>
            {
                if (regionId is not null && !await context.Regions.AnyAsync(row => row.Id == regionId, cancellationToken))
                {
                    throw Invalid("Region does not exist.");
                }

                if (groupId is not null)
                {
                    NodeGroupRow? group = await context.NodeGroups.AsNoTracking().SingleOrDefaultAsync(row => row.Id == groupId, cancellationToken);
                    if (group is null)
                    {
                        throw Invalid("Node group does not exist.");
                    }

                    if (group.RegionId != regionId)
                    {
                        throw Invalid("Node and node group must belong to the same region.");
                    }
                }

                NodeRow? beforeRow = id is null ? null : await context.Nodes.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
                NodeResource? before = null;
                string cipher = token is null ? string.Empty : _tokens.Protect(token);
                if (beforeRow is not null)
                {
                    string? agentId = await context.NodeAgents.AsNoTracking().Where(row => row.NodeId == id).Select(row => row.AgentId).SingleOrDefaultAsync(cancellationToken);
                    before = ToNode(beforeRow, agentId);
                    name = before.Name;
                    Revision(input.Revision, before.Revision);
                    if (token is null)
                    {
                        cipher = beforeRow.RpcTokenCipher;
                    }
                }
                else if (id is not null)
                {
                    throw Missing();
                }

                DateTime now = DateTime.UtcNow;
                NodeResource after = new(key, name!, displayName, address, regionId, groupId, input.Enabled, input.Maintenance, input.AllowSelfSignedCertificate, !string.IsNullOrEmpty(cipher), (before?.Revision ?? 0) + 1, before?.CreatedAt ?? Utc(now), Utc(now), null)
                {
                    AgentId = before?.AgentId,
                };
                if (before is null)
                {
                    context.Nodes.Add(new NodeRow
                    {
                        Id = key,
                        Name = name!,
                        DisplayName = displayName,
                        Address = address,
                        RegionId = regionId,
                        GroupId = groupId,
                        Enabled = input.Enabled,
                        Maintenance = input.Maintenance,
                        AllowSelfSigned = input.AllowSelfSignedCertificate,
                        RpcTokenCipher = cipher,
                        Revision = 1,
                        CreatedAt = now,
                        UpdatedAt = now,
                    });
                }
                else
                {
                    int changed = await context.Nodes.Where(row => row.Id == id && row.Revision == input.Revision)
                        .ExecuteUpdateAsync(
                            update => update.SetProperty(row => row.DisplayName, displayName)
                                .SetProperty(row => row.Address, address)
                                .SetProperty(row => row.RegionId, regionId)
                                .SetProperty(row => row.GroupId, groupId)
                                .SetProperty(row => row.Enabled, input.Enabled)
                                .SetProperty(row => row.Maintenance, input.Maintenance)
                                .SetProperty(row => row.AllowSelfSigned, input.AllowSelfSignedCertificate)
                                .SetProperty(row => row.RpcTokenCipher, cipher)
                                .SetProperty(row => row.Revision, row => row.Revision + 1)
                                .SetProperty(row => row.UpdatedAt, now)
                                .SetProperty(row => row.LastCheckAt, (DateTime?)null)
                                .SetProperty(row => row.LastCheckJson, (string?)null),
                            cancellationToken);
                    if (changed != 1)
                    {
                        throw Conflict("The resource was modified by another request. Refresh and try again.");
                    }
                }

                await AuditAsync(context, actor, id is null ? "node.create" : "node.update", key, correlation, before, new NodeAuditPayload(after, token is not null), cancellationToken, name);
                return after;
            },
            cancellationToken);
    }

    public async Task<ImageResource> SaveImageAsync(string? id, ImageInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        string name = Text(input.Name, "Image name", 100);
        string file = input.File ?? string.Empty;
        if (!_imageFile.IsMatch(file) || input.Architecture != "x86_64")
        {
            throw Invalid("Image must be a safe qcow2 file name and architecture must be x86_64.");
        }

        string family = OptionalText(input.OsFamily, 100);
        string description = OptionalText(input.Description, 1000);
        string key = id ?? Guid.NewGuid().ToString("N");
        return await MutateAsync(
            async context =>
            {
                ImageCatalogRow? beforeRow = id is null ? null : await context.ImageCatalog.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
                ImageResource? before = beforeRow is null ? null : ToImage(beforeRow);
                if (id is not null)
                {
                    if (before is null)
                    {
                        throw Missing();
                    }

                    Revision(input.Revision, before.Revision);
                }

                DateTime now = DateTime.UtcNow;
                ImageResource after = new(key, name, file, family, "x86_64", description, input.Enabled, (before?.Revision ?? 0) + 1, before?.CreatedAt ?? Utc(now), Utc(now));
                if (before is null)
                {
                    context.ImageCatalog.Add(new ImageCatalogRow
                    {
                        Id = key,
                        Name = name,
                        FileName = file,
                        OsFamily = family,
                        Architecture = "x86_64",
                        Description = description,
                        Enabled = input.Enabled,
                        Revision = 1,
                        CreatedAt = now,
                        UpdatedAt = now,
                    });
                }
                else
                {
                    int changed = await context.ImageCatalog.Where(row => row.Id == id && row.Revision == input.Revision)
                        .ExecuteUpdateAsync(
                            update => update.SetProperty(row => row.Name, name)
                                .SetProperty(row => row.FileName, file)
                                .SetProperty(row => row.OsFamily, family)
                                .SetProperty(row => row.Architecture, "x86_64")
                                .SetProperty(row => row.Description, description)
                                .SetProperty(row => row.Enabled, input.Enabled)
                                .SetProperty(row => row.Revision, row => row.Revision + 1)
                                .SetProperty(row => row.UpdatedAt, now),
                            cancellationToken);
                    if (changed != 1)
                    {
                        throw Conflict("The resource was modified by another request. Refresh and try again.");
                    }
                }

                await AuditAsync(context, actor, id is null ? "image.create" : "image.update", key, correlation, before, after, cancellationToken);
                return after;
            },
            cancellationToken);
    }

    public async Task DeleteAsync(string kind, string id, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        string normalizedKind = kind == "nodegroups" ? "node-groups" : kind;
        string action = normalizedKind switch
        {
            "regions" => "region.delete",
            "node-groups" => "node-group.delete",
            "nodes" => "node.delete",
            "images" => "image.delete",
            _ => throw Missing(),
        };

        await MutateAsync(
            async context =>
            {
                bool deleted;
                switch (normalizedKind)
                {
                    case "regions":
                        {
                            RegionRow? row = await context.Regions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
                            if (row is null)
                            {
                                throw Missing();
                            }

                            Revision(revision, row.Revision);
                            deleted = await context.Regions.Where(item => item.Id == id && item.Revision == revision).ExecuteDeleteAsync(cancellationToken) == 1;
                            break;
                        }

                    case "node-groups":
                        {
                            NodeGroupRow? row = await context.NodeGroups.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
                            if (row is null)
                            {
                                throw Missing();
                            }

                            Revision(revision, row.Revision);
                            deleted = await context.NodeGroups.Where(item => item.Id == id && item.Revision == revision).ExecuteDeleteAsync(cancellationToken) == 1;
                            break;
                        }

                    case "nodes":
                        {
                            NodeRow? row = await context.Nodes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
                            if (row is null)
                            {
                                throw Missing();
                            }

                            Revision(revision, row.Revision);
                            deleted = await context.Nodes.Where(item => item.Id == id && item.Revision == revision).ExecuteDeleteAsync(cancellationToken) == 1;
                            break;
                        }

                    default:
                        {
                            ImageCatalogRow? row = await context.ImageCatalog.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
                            if (row is null)
                            {
                                throw Missing();
                            }

                            Revision(revision, row.Revision);
                            deleted = await context.ImageCatalog.Where(item => item.Id == id && item.Revision == revision).ExecuteDeleteAsync(cancellationToken) == 1;
                            break;
                        }
                }

                if (!deleted)
                {
                    throw Conflict("The resource was modified by another request. Refresh and try again.");
                }

                // Directory deletion never removes a VM, disk, or physical backing image.
                await AuditAsync(context, actor, action, id, correlation, new ResourceDeleteTargetPayload(id, revision), new DeletedResponse(), cancellationToken);
                return true;
            },
            cancellationToken);
    }

    public async Task SaveCheckAsync(string id, long revision, NodeCheckResult check, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        await MutateAsync(
            async context =>
            {
                int changed = await context.Nodes.Where(row => row.Id == id && row.Revision == revision)
                    .ExecuteUpdateAsync(
                        update => update.SetProperty(row => row.LastCheckAt, check.CheckedAt.UtcDateTime)
                            .SetProperty(row => row.LastCheckJson, JsonSerializer.Serialize(check, _json)),
                        cancellationToken);
                if (changed != 1)
                {
                    throw Conflict("Node configuration changed during probe. Check again.");
                }

                await AuditAsync(context, actor, "node.check", id, correlation, null, check, cancellationToken);
                return true;
            },
            cancellationToken);
    }

    private async Task<T> MutateAsync<T>(Func<ControlDbContext, Task<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            await using ControlDbContext context = database.CreateContext();
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            await context.LockResourcesAsync(cancellationToken);
            T result = await action(context);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception exception) when (ControlDatabase.IsUniqueViolation(exception) || ControlDatabase.IsForeignKeyViolation(exception))
        {
            throw Conflict(ControlDatabase.IsUniqueViolation(exception) ? "Name or file name already exists." : "Resource is still referenced or a related resource changed.");
        }
    }

    private static async Task AuditAsync(ControlDbContext context, AdminActor actor, string action, string target, string correlation, object? before, object? after, CancellationToken cancellationToken, string? node = null)
    {
        await AuditWriter.WriteAsync(context, new AuditEntry(actor.Id, actor.UserName, action, target, "succeeded", node, null, correlation, JsonSerializer.Serialize(new ResourceAuditPayload(before, after), _json)), cancellationToken);
    }

    private sealed record NodeAuditPayload(NodeResource Node, bool RpcTokenReplaced);

    private sealed record ResourceDeleteTargetPayload(string Id, long Revision);

    private sealed record ResourceAuditPayload(object? Before, object? After);

    private static async Task<NodeResource?> FindNodeByIdAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        NodeRow? row = await context.Nodes.AsNoTracking().SingleOrDefaultAsync(node => node.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        string? agentId = await context.NodeAgents.AsNoTracking().Where(agent => agent.NodeId == id).Select(agent => agent.AgentId).SingleOrDefaultAsync(cancellationToken);
        return ToNode(row, agentId);
    }

    private static RegionResource ToRegion(RegionRow row)
    {
        return new(row.Id, row.Name, row.Description, row.Revision, Utc(row.CreatedAt), Utc(row.UpdatedAt));
    }

    private static NodeGroupResource ToGroup(NodeGroupRow row)
    {
        return new(row.Id, row.RegionId, row.Name, row.Description, row.Revision, Utc(row.CreatedAt), Utc(row.UpdatedAt));
    }

    private static NodeResource ToNode(NodeRow row, string? agentId)
    {
        return new(row.Id, row.Name, row.DisplayName, row.Address, row.RegionId, row.GroupId, row.Enabled, row.Maintenance, row.AllowSelfSigned, !string.IsNullOrEmpty(row.RpcTokenCipher), row.Revision, Utc(row.CreatedAt), Utc(row.UpdatedAt), row.LastCheckJson is null ? null : JsonSerializer.Deserialize<NodeCheckResult>(row.LastCheckJson, _json))
        {
            AgentId = agentId,
        };
    }

    private NodeConnection ToConnection(NodeRow row, string? agentId)
    {
        return new NodeConnection(row.Name, row.Address, row.AllowSelfSigned, string.IsNullOrEmpty(row.RpcTokenCipher) ? string.Empty : _tokens.Unprotect(row.RpcTokenCipher), row.Maintenance)
        {
            Id = row.Id,
            AgentId = agentId,
        };
    }

    private static ImageResource ToImage(ImageCatalogRow row)
    {
        return new(row.Id, row.Name, row.FileName, row.OsFamily, row.Architecture, row.Description, row.Enabled, row.Revision, Utc(row.CreatedAt), Utc(row.UpdatedAt));
    }

    private static DateTimeOffset Utc(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    private static string Text(string? value, string name, int limit)
    {
        string result = value?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(result) || result.Length > limit || result.Any(char.IsControl))
        {
            throw Invalid($"{name} is required and must be at most {limit} characters.");
        }

        return result;
    }

    private static string OptionalText(string? value, int limit)
    {
        string result = value?.Trim() ?? string.Empty;
        if (result.Length > limit)
        {
            throw Invalid($"Description must be at most {limit} characters.");
        }

        return result;
    }

    private static string? OptionalId(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static void Revision(long requested, long actual)
    {
        if (requested != actual || requested < 1)
        {
            throw Conflict("The resource was modified by another request. Refresh and try again.");
        }
    }

    private static string ValidateNodeName(string? name)
    {
        if (name is null || !_nodeName.IsMatch(name))
        {
            throw Invalid("Node name must be 1-63 letters, digits, dots, underscores, or hyphens.");
        }

        return name.ToLowerInvariant();
    }

    private static string ValidateAddress(string? address)
    {
        if (address is null || address.Length > 2048 || address.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)) || !Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath != "/")
        {
            throw Invalid("Node address must be an HTTPS root URL without path, credentials, query, or fragment.");
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }

    private static ResourceException Invalid(string message)
    {
        return new(message, StatusCodes.Status400BadRequest);
    }

    private static ResourceException Conflict(string message)
    {
        return new(message, StatusCodes.Status409Conflict);
    }

    private static ResourceException Missing()
    {
        return new("Resource not found.", StatusCodes.Status404NotFound);
    }
}
