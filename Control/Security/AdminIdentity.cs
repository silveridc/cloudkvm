using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;

namespace Control.Security;

public static class AdminAuthenticationDefaults
{
    public const string Scheme = "Bearer";
}

public static class AdminPermissionPolicy
{
    public const string Prefix = "AdminPermission:";

    public static string For(string permission)
    {
        return Prefix + permission;
    }
}

public static class AdminSuperAdminPolicy
{
    public const string Name = "AdminSuperAdmin";
}

public interface IAdminSessionAuthenticator
{
    Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default);
}

public sealed record AdminActor(string Id, string UserName, string DisplayName, string Role, bool AllNodes, IReadOnlyList<string> Nodes)
{
    private IReadOnlyList<string>? _permissions;
    private bool? _allIpPools;
    private bool? _allImageVersions;

    // Direct builtin constructors remain compatible; database resolution always supplies this explicitly.
    public IReadOnlyList<string> Permissions
    {
        get => _permissions ?? AdminPermissions.ForRole(Role);
        init => _permissions = value;
    }

    public long RoleRevision { get; init; }

    public bool AllIpPools
    {
        get => _allIpPools ?? IsSuperAdministrator;
        init => _allIpPools = value;
    }

    public IReadOnlyList<string> IpPoolIds { get; init; } = [];

    public bool AllImageVersions
    {
        get => _allImageVersions ?? IsSuperAdministrator;
        init => _allImageVersions = value;
    }

    public IReadOnlyList<string> ImageVersionIds { get; init; } = [];

    public bool IsSuperAdministrator => Role == "administrator";

    public bool Can(string permission, string? node = null)
    {
        if (!AdminPermissions.IsKnown(permission) || !AdminPermissions.Grants(Permissions, permission)
            || (permission == "access.manage" && !IsSuperAdministrator))
        {
            return false;
        }

        if (AdminPermissions.IsGlobal(permission) && !AllNodes)
        {
            return false;
        }

        if ((permission == "ipam.manage" && !AllIpPools) || (permission == "images.manage" && !AllImageVersions))
        {
            return false;
        }

        if (node is null)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(node) && (AllNodes || (Nodes is not null && Nodes.Contains(node, StringComparer.OrdinalIgnoreCase)));
    }

    public bool CanIpPool(string permission, string poolId, string? node = null)
    {
        return permission is "ipam.read" or "ipam.manage" or "ipam.allocate" or "ipam.release"
            && !string.IsNullOrWhiteSpace(poolId) && Can(permission, node)
            && (AllIpPools || (IpPoolIds is not null && IpPoolIds.Contains(poolId, StringComparer.Ordinal)));
    }

    public bool CanImage(string permission, string versionId, string? node = null)
    {
        return permission is "images.read" or "images.manage" or "images.upload" or "images.use"
            && !string.IsNullOrWhiteSpace(versionId) && Can(permission, node)
            && (AllImageVersions || (ImageVersionIds is not null && ImageVersionIds.Contains(versionId, StringComparer.Ordinal)));
    }
}

public sealed record AdminPermissionDescriptor(string Name, string DisplayName, string Description, string Scope);

public static partial class AdminPermissions
{
    private static readonly IReadOnlyList<AdminPermissionDescriptor> _catalog = Array.AsReadOnly<AdminPermissionDescriptor>(
    [
        new("nodes.read", "Read nodes", "Read node directory and status within node scope.", "node"),
        new("inventory.read", "Read inventory", "Read node inventory within node scope.", "node"),
        new("vm.read", "Read virtual machines", "Read managed virtual machines and their metadata.", "node"),
        new("operation.read", "Read operations", "Read operations within node scope.", "node"),
        new("network.read", "Read networks", "Read managed bridges and NAT rules.", "node"),
        new("vm.create", "Create virtual machines", "Create managed virtual machines; image and IP pool grants are separate.", "node"),
        new("vm.power", "Change virtual machine power", "Start, stop and restart managed virtual machines.", "node"),
        new("vm.delete", "Delete virtual machines", "Delete managed virtual machines subject to ownership checks.", "node"),
        new("vm.configure", "Configure virtual machines", "Change virtual machine CPU and memory configuration.", "node"),
        new("vm.resize", "Resize disks", "Expand eligible managed virtual machine disks.", "node"),
        new("vm.metadata.write", "Edit virtual machine metadata", "Change display names and notes without changing the host.", "node"),
        new("vm.console", "Open consoles", "Create a virtual machine console session.", "node"),
        new("vm.adopt", "Adopt virtual machines", "Discover, preflight and explicitly adopt existing virtual machines.", "node"),
        new("vm.credentials", "Reset VM credentials", "Reset guest password or SSH keys via guest agent.", "node"),
        new("vm.rescue", "Manage VM rescue mode", "Enter or exit rescue ISO mode for managed virtual machines.", "node"),
        new("vm.reinstall", "Reinstall virtual machines", "Rebuild system disk and cloud-init seed while preserving identity and network.", "node"),
        new("vm.snapshot", "Manage VM snapshots", "Create, revert, and delete snapshots for natively managed virtual machines.", "node"),
        new("vm.backup", "Manage VM backups", "Create, restore, delete backups, and manage backup policies.", "node"),
        new("storage.read", "Read storage and ISO", "List storage pools and managed ISO images within node scope.", "node"),
        new("storage.manage", "Manage VM data disks", "Create, resize, detach, and delete managed VM data disks.", "node"),
        new("iso.mount", "Mount or eject ISO", "Attach or detach managed ISO media on virtual machines.", "node"),
        new("firewall.manage", "Manage VM firewall", "Create or delete per-VM nftables firewall rules.", "node"),
        new("floatingip.manage", "Manage floating IPs", "Allocate, bind, unbind, and delete floating IP entries.", "node"),
        new("bandwidth.manage", "Manage bandwidth templates", "Create or delete reusable bandwidth limit templates.", "node"),
        new("vm.migrate", "Migrate virtual machines", "Run migration preflight and migrate managed virtual machines.", "node"),
        new("ha.manage", "Manage HA and replication", "Manage high-availability policies and replication jobs.", "node"),
        new("passthrough.read", "Read host passthrough devices", "List host PCI and USB devices within node scope.", "node"),
        new("passthrough.manage", "Manage VM passthrough", "Attach or detach PCI and USB passthrough devices (no vGPU).", "node"),
        new("alerts.read", "Read alerts", "Read threshold alert rules and alert events.", "global"),
        new("alerts.manage", "Manage alerts", "Create or delete threshold alert rules.", "global"),
        new("vm.write", "Legacy virtual machine writes", "Fixed alias for create, power, delete, configure and resize only.", "node"),
        new("network.bridge.create", "Create bridges", "Create managed bridges.", "node"),
        new("network.bridge.delete", "Delete bridges", "Delete managed bridges.", "node"),
        new("network.nat.create", "Create NAT rules", "Create managed NAT rules.", "node"),
        new("network.nat.delete", "Delete NAT rules", "Delete managed NAT rules.", "node"),
        new("network.write", "Legacy network writes", "Fixed alias for bridge and NAT rule creation and deletion only.", "node"),
        new("resources.write", "Manage resource directory", "Global directory changes require all nodes.", "global"),
        new("audit.read", "Read audit", "Read the global audit log; requires all nodes.", "global"),
        new("access.manage", "Manage access", "Reserved for the builtin administrator role.", "global"),
        new("ipam.read", "Read IP pools", "Read authorized IP pools within node scope.", "ipPool"),
        new("ipam.manage", "Manage IP pools", "Global IPAM directory changes require all nodes and all IP pools.", "global"),
        new("ipam.allocate", "Allocate IP addresses", "Allocate from authorized IP pools within node scope.", "ipPool"),
        new("ipam.release", "Release IP addresses", "Request evidence-based release within authorized IP pools and nodes.", "ipPool"),
        new("images.read", "Read image versions", "Read authorized image versions within node scope.", "imageVersion"),
        new("images.manage", "Manage image directory", "Global image directory changes require all nodes and all image versions.", "global"),
        new("images.upload", "Register images", "Track image registrations on authorized nodes. Registering existing files requires a builtin administrator.", "imageVersion"),
        new("images.use", "Use image versions", "Create virtual machines from authorized image versions and node replicas.", "imageVersion"),
    ]);

    private static readonly IReadOnlyList<string> _reader = Array.AsReadOnly<string>(
    [
        "nodes.read", "inventory.read", "vm.read", "network.read", "operation.read", "ipam.read", "images.read", "storage.read", "passthrough.read",
    ]);

    private static readonly IReadOnlyList<string> _operator = Expand(
    [
        .. _reader, "vm.write", "vm.console", "network.write", "vm.metadata.write", "images.use", "ipam.allocate", "ipam.release",
    ]);

    private static readonly IReadOnlyList<string> _administrator = Array.AsReadOnly(_catalog.Select(item => item.Name).ToArray());

    public static IReadOnlyList<AdminPermissionDescriptor> Catalog => _catalog;

    public static bool IsKnown(string permission)
    {
        return _catalog.Any(item => item.Name == permission);
    }

    public static bool IsGlobal(string permission)
    {
        return permission is "resources.write" or "audit.read" or "access.manage" or "ipam.manage" or "images.manage" or "alerts.read" or "alerts.manage";
    }

    public static bool Grants(IReadOnlyList<string> permissions, string permission)
    {
        return permissions.Contains(permission, StringComparer.Ordinal)
            || (permissions.Contains("vm.write", StringComparer.Ordinal) && permission is "vm.create" or "vm.power" or "vm.delete" or "vm.configure" or "vm.resize")
            || (permissions.Contains("network.write", StringComparer.Ordinal) && permission is "network.bridge.create" or "network.bridge.delete" or "network.nat.create" or "network.nat.delete");
    }

    public static IReadOnlyList<string> Expand(IReadOnlyList<string> permissions)
    {
        return Array.AsReadOnly(_catalog.Where(item => Grants(permissions, item.Name)).Select(item => item.Name).ToArray());
    }

    public static IReadOnlyList<string> ForRole(string? role)
    {
        return role switch
        {
            "administrator" => _administrator,
            "operator" => _operator,
            "reader" => _reader,
            _ => [],
        };
    }

    public static IReadOnlyList<AdminRoleDescriptor> DescribeRoles()
    {
        return
        [
            new("administrator", "administrator", "Administrator", "Builtin super administrator.", _administrator, 0, true),
            new("operator", "operator", "Operator", "Builtin node operator; new resource scopes default to empty.", _operator, 0, true),
            new("reader", "reader", "Reader", "Builtin read-only role; new resource scopes default to empty.", _reader, 0, true),
        ];
    }
}

public static class AdminIdentity
{
    private static readonly object _actorKey = new();
    private static readonly object _expiryKey = new();
    private static readonly object _sessionHashKey = new();

    public static AdminActor? Get(HttpContext context)
    {
        return context.Items.TryGetValue(_actorKey, out object? value) ? value as AdminActor : null;
    }

    public static AdminActor Require(HttpContext context)
    {
        return Get(context) ?? throw new InvalidOperationException("An authenticated administrator identity is required.");
    }

    internal static ClaimsPrincipal CreatePrincipal(AdminActor actor)
    {
        List<Claim> claims =
        [
            new Claim(ClaimTypes.NameIdentifier, actor.Id),
            new Claim(ClaimTypes.Name, actor.UserName),
            new Claim(ClaimTypes.Role, actor.Role),
            new Claim("all_nodes", actor.AllNodes ? "true" : "false"),
        ];
        foreach (string permission in actor.Permissions)
        {
            if (actor.Can(permission))
            {
                claims.Add(new Claim("permission", permission));
            }
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AdminAuthenticationDefaults.Scheme));
    }

    internal static void Set(HttpContext context, AdminActor actor, DateTimeOffset? expiresAt = null, string? sessionHash = null, ClaimsPrincipal? principal = null)
    {
        context.Items[_actorKey] = actor;
        context.Items[_expiryKey] = expiresAt;
        context.Items[_sessionHashKey] = sessionHash;
        context.User = principal ?? CreatePrincipal(actor);
    }

    internal static DateTimeOffset? GetExpiresAt(HttpContext context)
    {
        return context.Items.TryGetValue(_expiryKey, out object? value) && value is DateTimeOffset expiry ? expiry : null;
    }

    internal static string? GetSessionHash(HttpContext context)
    {
        return context.Items.TryGetValue(_sessionHashKey, out object? value) ? value as string : null;
    }
}

// Explicit marker for authenticated /api/v{version}/admin endpoints that do not require an RBAC permission.
[AttributeUsage(AttributeTargets.Method, Inherited = true)]
public sealed class AdminSelfServiceAttribute : Attribute
{
}

// Only a database-only metadata PUT may use this maintenance exemption.
[AttributeUsage(AttributeTargets.Method, Inherited = true)]
public sealed class ManagementMetadataOnlyAttribute : Attribute
{
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class AdminPermissionAttribute : AuthorizeAttribute
{
    public AdminPermissionAttribute(string permission)
    {
        Permission = permission;
        Policy = AdminPermissionPolicy.For(permission);
        AuthenticationSchemes = AdminAuthenticationDefaults.Scheme;
    }

    public string Permission { get; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
public sealed class AdminSuperAdminAttribute : AuthorizeAttribute
{
    public AdminSuperAdminAttribute()
    {
        Policy = AdminSuperAdminPolicy.Name;
        AuthenticationSchemes = AdminAuthenticationDefaults.Scheme;
    }
}
