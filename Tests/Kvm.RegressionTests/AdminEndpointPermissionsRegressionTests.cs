using Asp.Versioning;
using Control.Controllers;
using Control.Data.Context;
using Control.Images;
using Control.Middlewares;
using Control.Model.Options;
using Control.Resources;
using Control.Security;
using Control.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;

public static class AdminEndpointPermissionsRegressionTests
{
    private const string _adminToken = "endpoint-admin-token";
    private const string _readerToken = "endpoint-reader-token";
    private const string _uploaderToken = "endpoint-uploader-token";
    private const string _scopedAdminToken = "endpoint-scoped-admin-token";
    private const string _images = "/api/v1/admin/images";
    private const string _fixture = "/api/v1/admin/permissionfixture";
    private const string _password = "Endpoint-regression-password-74af";
    private const string _unprivilegedToken = "endpoint-unprivileged-token";
    private const string _permissionTokenPrefix = "endpoint-permission:";
    private const string _restrictedAdminToken = "endpoint-admin-without-permissions";
    private const string _adminRoute = "/api/v{version:apiVersion}/admin";
    private static readonly Lazy<Task<Endpoint[]>> _productionEndpoints = new(ReadProductionEndpointsAsync);

    public static async Task<string> GetPermissionAsync<TController>(string method)
        where TController : ControllerBase
    {
        Endpoint[] endpoints = (await _productionEndpoints.Value)
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
                && action.ControllerTypeInfo.AsType() == typeof(TController) && action.MethodInfo.Name == method).ToArray();
        Assert(endpoints.Length > 0, $"Missing real MVC endpoint for {typeof(TController).Name}.{method}.");
        string[] permissions = endpoints.Select(endpoint =>
        {
            IReadOnlyList<AdminPermissionAttribute> metadata = endpoint.Metadata.GetOrderedMetadata<AdminPermissionAttribute>();
            Assert(metadata.Count == 1, $"Every selector of {typeof(TController).Name}.{method} must carry exactly one permission.");
            return metadata[0].Permission;
        }).Distinct(StringComparer.Ordinal).ToArray();
        Assert(permissions.Length == 1, $"All selectors of {typeof(TController).Name}.{method} must agree on their permission.");
        return permissions[0];
    }

    private static async Task<Endpoint[]> ReadProductionEndpointsAsync()
    {
        await using WebApplication app = await CreateApplicationAsync(AdminEndpointPermissionCatalog.CreateDefault(), endpointProbe: new EndpointProbe());
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).ToArray();
    }

    private static Dictionary<(Type Controller, string Method), ActionBaseline> CreateControllerBaseline()
    {
        // Frozen from pre-migration declarations, including the OperationsController class attribute.
        // Keep literal permissions independent of CreateDefault and the permission constant hierarchy.
        Dictionary<(Type Controller, string Method), ActionBaseline> expected = [];
        AddController<AccessController>(
            expected,
            _adminRoute,
            new(nameof(AccessController.Login), null, "POST", "auth/login", Anonymous: true),
            new(nameof(AccessController.Me), null, "GET", "auth/me", SelfService: true),
            new(nameof(AccessController.Logout), null, "POST", "auth/logout", SelfService: true),
            new(nameof(AccessController.ListUsers), "access.manage", "GET", "access/users"),
            new(nameof(AccessController.GetUser), "access.manage", "GET", "access/users/{id}"),
            new(nameof(AccessController.CreateUser), "access.manage", "POST", "access/users"),
            new(nameof(AccessController.UpdateUser), "access.manage", "PUT", "access/users/{id}"),
            new(nameof(AccessController.DeleteUser), "access.manage", "DELETE", "access/users/{id}"),
            new(nameof(AccessController.Permissions), null, "GET", "access/permissions", SelfService: true),
            new(nameof(AccessController.ListRoles), "access.manage", "GET", "access/roles"),
            new(nameof(AccessController.GetRole), "access.manage", "GET", "access/roles/{id}"),
            new(nameof(AccessController.CreateRole), "access.manage", "POST", "access/roles"),
            new(nameof(AccessController.UpdateRole), "access.manage", "PUT", "access/roles/{id}"),
            new(nameof(AccessController.DeleteRole), "access.manage", "DELETE", "access/roles/{id}"),
            new(nameof(AccessController.ListAudit), "audit.read", "GET", "audits"));
        AddController<AgentCapabilitiesController>(
            expected,
            _adminRoute,
            new(nameof(AgentCapabilitiesController.GetCapabilities), "nodes.read", "GET", "clusters/{node}/capabilities"),
            new(nameof(AgentCapabilitiesController.BindAgent), null, "PUT", "resources/nodes/{id}/agentbinding", SuperAdmin: true));
        AddController<ClustersController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(ClustersController.ListClusters), "nodes.read", "GET", string.Empty),
            new(nameof(ClustersController.GetHostStatus), "nodes.read", "GET", "{node}"),
            new(nameof(ClustersController.GetInventory), "inventory.read", "GET", "{node}/inventory"),
            new(nameof(ClustersController.ListVirtualMachines), "vm.read", "GET", "{node}/vms"),
            new(nameof(ClustersController.ListAdoptionCandidates), "vm.adopt", "GET", "{node}/adoptions/candidates"),
            new(nameof(ClustersController.GetAdoptionPreview), "vm.adopt", "GET", "{node}/vms/{name}/adoption"),
            new(nameof(ClustersController.AdoptExistingVirtualMachine), "vm.adopt", "POST", "{node}/vms/{name}/adoption"),
            new(nameof(ClustersController.GetVirtualMachine), "vm.read", "GET", "{node}/vms/{name}"),
            new(nameof(ClustersController.ChangePowerState), "vm.power", "POST", "{node}/vms/{name}/power"),
            new(nameof(ClustersController.CreateVirtualMachine), "vm.create", "POST", "{node}/vms"),
            new(nameof(ClustersController.DeleteVirtualMachine), "vm.delete", "DELETE", "{node}/vms/{name}"),
            new(nameof(ClustersController.GetVirtualMachineConfig), "vm.read", "GET", "{node}/vms/{name}/config"),
            new(nameof(ClustersController.UpdateVirtualMachineConfig), "vm.configure", "PUT", "{node}/vms/{name}/config"),
            new(nameof(ClustersController.ResizeVirtualMachineDisk), "vm.resize", "PUT", "{node}/vms/{name}/disk"),
            new(nameof(ClustersController.OpenVncConsole), "vm.console", "POST", "{node}/vms/{name}/consoles"));
        AddController<HostDiagnosticsController>(
            expected,
            _adminRoute + "/clusters",
            new ActionBaseline(nameof(HostDiagnosticsController.Get), "inventory.read", "GET", "{node}/diagnostics", SuperAdmin: true));
        AddController<ImagesController>(
            expected,
            _adminRoute + "/images",
            new(nameof(ImagesController.Versions), "images.read", "GET", "versions"),
            new(nameof(ImagesController.Version), "images.read", "GET", "versions/{id}"),
            new(nameof(ImagesController.CreateVersion), "images.manage", "POST", "versions"),
            new(nameof(ImagesController.UpdateVersion), "images.manage", "PUT", "versions/{id}"),
            new(nameof(ImagesController.Replicas), "images.read", "GET", "versions/{id}/replicas"),
            new(nameof(ImagesController.ImageDirectory), "images.upload", "GET", "directory", SuperAdmin: true),
            new(nameof(ImagesController.RegisterPath), "images.upload", "POST", "pathregistrations", SuperAdmin: true),
            new(nameof(ImagesController.Upload), "images.upload", "GET", "uploads/{id}"),
            new(nameof(ImagesController.CancelUpload), "images.upload", "POST", "uploads/{id}/cancel"),
            new(nameof(ImagesController.ReconcileUpload), "images.upload", "POST", "uploads/{id}/reconcile"),
            new(nameof(ImagesController.AbortUpload), "images.upload", "POST", "uploads/{id}/abort"),
            new(nameof(ImagesController.RegisterExisting), "images.upload", "POST", "uploads/existing", SuperAdmin: true));
        AddController<IpamController>(
            expected,
            _adminRoute + "/ipam",
            new(nameof(IpamController.Pools), "ipam.read", "GET", "pools"),
            new(nameof(IpamController.Pool), "ipam.read", "GET", "pools/{id}"),
            new(nameof(IpamController.CreatePool), "ipam.manage", "POST", "pools"),
            new(nameof(IpamController.UpdatePool), "ipam.manage", "PUT", "pools/{id}"),
            new(nameof(IpamController.DeletePool), "ipam.manage", "DELETE", "pools/{id}"),
            new(nameof(IpamController.Addresses), "ipam.read", "GET", "pools/{id}/addresses"),
            new(nameof(IpamController.RegisterAddresses), "ipam.manage", "POST", "pools/{id}/addresses"),
            new(nameof(IpamController.DeleteAddress), "ipam.manage", "DELETE", "pools/{id}/addresses/{addressId}"),
            new(nameof(IpamController.Bindings), "ipam.read", "GET", "pools/{id}/bindings"),
            new(nameof(IpamController.Binding), "ipam.read", "GET", "bindings/{id}"));
        AddController<MetricsHistoryController>(
            expected,
            _adminRoute + "/clusters",
            new ActionBaseline(nameof(MetricsHistoryController.GetHistory), "vm.read", "GET", "{node}/vms/{name}/metrics/history"));
        AddController<NetworksController>(
            expected,
            _adminRoute + "/clusters/{node}/networks",
            new(nameof(NetworksController.ListBridges), "network.read", "GET", "bridges"),
            new(nameof(NetworksController.CreateBridge), "network.bridge.create", "POST", "bridges"),
            new(nameof(NetworksController.DeleteBridge), "network.bridge.delete", "DELETE", "bridges/{name}"),
            new(nameof(NetworksController.ListNatRules), "network.read", "GET", "natrules"),
            new(nameof(NetworksController.CreateNatRule), "network.nat.create", "POST", "natrules"),
            new(nameof(NetworksController.DeleteNatRule), "network.nat.delete", "DELETE", "natrules/{id}"));
        AddController<OperationsController>(
            expected,
            _adminRoute + "/clusters/{node}/operations",
            new(nameof(OperationsController.Cancel), "operation.read", "POST", "{id}/cancel"),
            new(nameof(OperationsController.List), "operation.read", "GET", string.Empty),
            new(nameof(OperationsController.Page), "operation.read", "GET", "page"),
            new(nameof(OperationsController.Pending), "operation.read", "GET", "pending"),
            new(nameof(OperationsController.Get), "operation.read", "GET", "{id}"));
        AddController<OperationsEnhancedController>(
            expected,
            _adminRoute,
            new(nameof(OperationsEnhancedController.ListAlertRules), "alerts.read", "GET", "alerts/rules"),
            new(nameof(OperationsEnhancedController.CreateAlertRule), "alerts.manage", "POST", "alerts/rules"),
            new(nameof(OperationsEnhancedController.DeleteAlertRule), "alerts.manage", "DELETE", "alerts/rules/{id}"),
            new(nameof(OperationsEnhancedController.ListAlertEvents), "alerts.read", "GET", "alerts/events"),
            new(nameof(OperationsEnhancedController.ListTokens), null, "GET", "tokens", SelfService: true),
            new(nameof(OperationsEnhancedController.CreateToken), null, "POST", "tokens", SelfService: true),
            new(nameof(OperationsEnhancedController.RevokeToken), null, "DELETE", "tokens/{id}", SelfService: true),
            new(nameof(OperationsEnhancedController.GetTotpStatus), null, "GET", "auth/totp", SelfService: true),
            new(nameof(OperationsEnhancedController.SetupTotp), null, "POST", "auth/totp/setup", SelfService: true),
            new(nameof(OperationsEnhancedController.EnableTotp), null, "POST", "auth/totp/enable", SelfService: true),
            new(nameof(OperationsEnhancedController.DisableTotp), null, "POST", "auth/totp/disable", SelfService: true));
        AddController<ProvisioningController>(
            expected,
            _adminRoute + "/clusters/{node}/provisioning",
            new(nameof(ProvisioningController.Get), "vm.read", "GET", "{id}"),
            new(nameof(ProvisioningController.Reconcile), "vm.read", "POST", "{id}/reconcile"),
            new(nameof(ProvisioningController.Terminate), "vm.create", "POST", "{id}/terminate"));
        AddController<ResourcesController>(
            expected,
            _adminRoute + "/resources",
            new(nameof(ResourcesController.Regions), "nodes.read", "GET", "regions"),
            new(nameof(ResourcesController.Region), "nodes.read", "GET", "regions/{id}"),
            new(nameof(ResourcesController.CreateRegion), "resources.write", "POST", "regions"),
            new(nameof(ResourcesController.UpdateRegion), "resources.write", "PUT", "regions/{id}"),
            new(nameof(ResourcesController.DeleteRegion), "resources.write", "DELETE", "regions/{id}"),
            new(nameof(ResourcesController.Groups), "nodes.read", "GET", "nodegroups"),
            new(nameof(ResourcesController.Group), "nodes.read", "GET", "nodegroups/{id}"),
            new(nameof(ResourcesController.CreateGroup), "resources.write", "POST", "nodegroups"),
            new(nameof(ResourcesController.UpdateGroup), "resources.write", "PUT", "nodegroups/{id}"),
            new(nameof(ResourcesController.DeleteGroup), "resources.write", "DELETE", "nodegroups/{id}"),
            new(nameof(ResourcesController.Nodes), "nodes.read", "GET", "nodes"),
            new(nameof(ResourcesController.Node), "nodes.read", "GET", "nodes/{id}"),
            new(nameof(ResourcesController.CreateNode), "resources.write", "POST", "nodes"),
            new(nameof(ResourcesController.UpdateNode), "resources.write", "PUT", "nodes/{id}"),
            new(nameof(ResourcesController.DeleteNode), "resources.write", "DELETE", "nodes/{id}"),
            new(nameof(ResourcesController.Check), "nodes.read", "POST", "nodes/{id}/check"),
            new(nameof(ResourcesController.Images), "inventory.read", "GET", "images"),
            new(nameof(ResourcesController.Image), "inventory.read", "GET", "images/{id}"),
            new(nameof(ResourcesController.CreateImage), "resources.write", "POST", "images"),
            new(nameof(ResourcesController.UpdateImage), "resources.write", "PUT", "images/{id}"),
            new(nameof(ResourcesController.DeleteImage), "resources.write", "DELETE", "images/{id}"));
        AddController<VirtualMachineMetadataController>(
            expected,
            _adminRoute + "/clusters",
            new ActionBaseline(nameof(VirtualMachineMetadataController.Save), "vm.metadata.write", "PUT", "{node}/vms/{name}/metadata", MetadataOnly: true));
        AddController<VmLifecycleController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(VmLifecycleController.ResetCredentials), "vm.credentials", "POST", "{node}/vms/{name}/credentials"),
            new(nameof(VmLifecycleController.GetRescueMode), "vm.read", "GET", "{node}/vms/{name}/rescue"),
            new(nameof(VmLifecycleController.SetRescueMode), "vm.rescue", "PUT", "{node}/vms/{name}/rescue"),
            new(nameof(VmLifecycleController.Reinstall), "vm.reinstall", "POST", "{node}/vms/{name}/reinstall"),
            new(nameof(VmLifecycleController.Recycle), "vm.delete", "POST", "{node}/vms/{name}/recycle"),
            new(nameof(VmLifecycleController.ListRecycleBin), "vm.read", "GET", "{node}/recyclebin"),
            new(nameof(VmLifecycleController.GetRecycleBinItem), "vm.read", "GET", "{node}/recyclebin/{id}"),
            new(nameof(VmLifecycleController.Restore), "vm.delete", "POST", "{node}/recyclebin/{id}/restore"),
            new(nameof(VmLifecycleController.Purge), "vm.delete", "DELETE", "{node}/recyclebin/{id}"),
            new(nameof(VmLifecycleController.ConvertToTemplate), "vm.configure", "POST", "{node}/vms/{name}/template"),
            new(nameof(VmLifecycleController.Clone), "vm.create", "POST", "{node}/vms/{name}/clone"),
            new(nameof(VmLifecycleController.GetHardwareOptions), "vm.read", "GET", "{node}/vms/{name}/hardware"),
            new(nameof(VmLifecycleController.UpdateHardwareOptions), "vm.configure", "PUT", "{node}/vms/{name}/hardware"),
            new(nameof(VmLifecycleController.UpdateCloudInit), "vm.configure", "PUT", "{node}/vms/{name}/cloudinit"));
        AddController<VmNetworkController>(
            expected,
            _adminRoute + "/clusters",
            new ActionBaseline(nameof(VmNetworkController.Get), "vm.read", "GET", "{node}/vms/{name}/network"));
        AddController<VmOperationsController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(VmOperationsController.GetPolicy), "vm.read", "GET", "{node}/vms/{name}/policy"),
            new(nameof(VmOperationsController.UpdatePolicy), "vm.configure", "PUT", "{node}/vms/{name}/policy"),
            new(nameof(VmOperationsController.BatchPower), "vm.power", "POST", "{node}/vms/power/batch"));
        AddController<VmProtectionController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(VmProtectionController.ListSnapshots), "vm.read", "GET", "{node}/vms/{name}/snapshots"),
            new(nameof(VmProtectionController.CreateSnapshot), "vm.snapshot", "POST", "{node}/vms/{name}/snapshots"),
            new(nameof(VmProtectionController.RevertSnapshot), "vm.snapshot", "POST", "{node}/vms/{name}/snapshots/{snapshotName}/revert"),
            new(nameof(VmProtectionController.DeleteSnapshot), "vm.snapshot", "DELETE", "{node}/vms/{name}/snapshots/{snapshotName}"),
            new(nameof(VmProtectionController.ListBackups), "vm.read", "GET", "{node}/vms/{name}/backups"),
            new(nameof(VmProtectionController.CreateBackup), "vm.backup", "POST", "{node}/vms/{name}/backups"),
            new(nameof(VmProtectionController.RestoreBackup), "vm.backup", "POST", "{node}/vms/{name}/backups/{backupId}/restore"),
            new(nameof(VmProtectionController.DeleteBackup), "vm.backup", "DELETE", "{node}/vms/{name}/backups/{backupId}"),
            new(nameof(VmProtectionController.GetBackupPolicy), "vm.read", "GET", "{node}/vms/{name}/backuppolicy"),
            new(nameof(VmProtectionController.UpsertBackupPolicy), "vm.backup", "PUT", "{node}/vms/{name}/backuppolicy"),
            new(nameof(VmProtectionController.DeleteBackupPolicy), "vm.backup", "DELETE", "{node}/vms/{name}/backuppolicy"));
        AddController<StorageController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(StorageController.ListPools), "storage.read", "GET", "{node}/storage/pools"),
            new(nameof(StorageController.ListIsos), "storage.read", "GET", "{node}/storage/isos"),
            new(nameof(StorageController.GetMedia), "vm.read", "GET", "{node}/vms/{name}/media"),
            new(nameof(StorageController.MountIso), "iso.mount", "PUT", "{node}/vms/{name}/media"),
            new(nameof(StorageController.EjectIso), "iso.mount", "DELETE", "{node}/vms/{name}/media"),
            new(nameof(StorageController.ListDataDisks), "vm.read", "GET", "{node}/vms/{name}/disks"),
            new(nameof(StorageController.CreateDataDisk), "storage.manage", "POST", "{node}/vms/{name}/disks"),
            new(nameof(StorageController.ResizeDataDisk), "storage.manage", "PUT", "{node}/vms/{name}/disks/{target}"),
            new(nameof(StorageController.DetachDataDisk), "storage.manage", "DELETE", "{node}/vms/{name}/disks/{target}"));
        AddController<NetworkSecurityController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(NetworkSecurityController.ListFirewallRules), "network.read", "GET", "{node}/vms/{name}/firewall"),
            new(nameof(NetworkSecurityController.AddFirewallRule), "firewall.manage", "POST", "{node}/vms/{name}/firewall"),
            new(nameof(NetworkSecurityController.DeleteFirewallRule), "firewall.manage", "DELETE", "{node}/vms/{name}/firewall/{ruleId}"),
            new(nameof(NetworkSecurityController.ListFloatingIps), "network.read", "GET", "{node}/floatingips"),
            new(nameof(NetworkSecurityController.CreateFloatingIp), "floatingip.manage", "POST", "{node}/floatingips"),
            new(nameof(NetworkSecurityController.BindFloatingIp), "floatingip.manage", "POST", "{node}/floatingips/{id}/bind"),
            new(nameof(NetworkSecurityController.UnbindFloatingIp), "floatingip.manage", "POST", "{node}/floatingips/{id}/unbind"),
            new(nameof(NetworkSecurityController.DeleteFloatingIp), "floatingip.manage", "DELETE", "{node}/floatingips/{id}"),
            new(nameof(NetworkSecurityController.ListBandwidthTemplates), "network.read", "GET", "{node}/bandwidthtemplates"),
            new(nameof(NetworkSecurityController.CreateBandwidthTemplate), "bandwidth.manage", "POST", "{node}/bandwidthtemplates"),
            new(nameof(NetworkSecurityController.DeleteBandwidthTemplate), "bandwidth.manage", "DELETE", "{node}/bandwidthtemplates/{id}"));
        AddController<HighAvailabilityController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(HighAvailabilityController.PreflightMigration), "vm.migrate", "GET", "{node}/vms/{name}/migration/preflight"),
            new(nameof(HighAvailabilityController.Migrate), "vm.migrate", "POST", "{node}/vms/{name}/migration"),
            new(nameof(HighAvailabilityController.ListHaPolicies), "vm.read", "GET", "{node}/ha"),
            new(nameof(HighAvailabilityController.UpsertHaPolicy), "ha.manage", "PUT", "{node}/vms/{name}/ha"),
            new(nameof(HighAvailabilityController.DeleteHaPolicy), "ha.manage", "DELETE", "{node}/vms/{name}/ha"),
            new(nameof(HighAvailabilityController.ListReplications), "vm.read", "GET", "{node}/replications"),
            new(nameof(HighAvailabilityController.CreateReplication), "ha.manage", "POST", "{node}/vms/{name}/replications"),
            new(nameof(HighAvailabilityController.DeleteReplication), "ha.manage", "DELETE", "{node}/replications/{id}"));
        AddController<PassthroughController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(PassthroughController.ListPciDevices), "passthrough.read", "GET", "{node}/hardware/pci"),
            new(nameof(PassthroughController.ListUsbDevices), "passthrough.read", "GET", "{node}/hardware/usb"),
            new(nameof(PassthroughController.GetVmPassthrough), "vm.read", "GET", "{node}/vms/{name}/passthrough"),
            new(nameof(PassthroughController.AttachPci), "passthrough.manage", "POST", "{node}/vms/{name}/passthrough/pci"),
            new(nameof(PassthroughController.DetachPci), "passthrough.manage", "DELETE", "{node}/vms/{name}/passthrough/pci/{address}"),
            new(nameof(PassthroughController.AttachUsb), "passthrough.manage", "POST", "{node}/vms/{name}/passthrough/usb"),
            new(nameof(PassthroughController.DetachUsb), "passthrough.manage", "DELETE", "{node}/vms/{name}/passthrough/usb/{vendorProduct}"));
        AddController<VmResourceLimitsController>(
            expected,
            _adminRoute + "/clusters",
            new(nameof(VmResourceLimitsController.Get), "vm.read", "GET", "{node}/vms/{name}/limits"),
            new(nameof(VmResourceLimitsController.Update), "vm.configure", "PUT", "{node}/vms/{name}/limits"));
        return expected;
    }

    private static void AddController<TController>(Dictionary<(Type Controller, string Method), ActionBaseline> expected, string prefix, params ActionBaseline[] actions)
        where TController : ControllerBase
    {
        foreach (ActionBaseline action in actions)
        {
            expected.Add((typeof(TController), action.Method), action with { Route = (prefix + "/" + action.Route).Trim('/') });
        }
    }

    private static async Task VerifyDefaultControllerPermissionsAsync(bool includeGuard)
    {
        EndpointProbe probe = new();
        await using WebApplication app = await CreateApplicationAsync(AdminEndpointPermissionCatalog.CreateDefault(), includeGuard: includeGuard, endpointProbe: probe);
        Endpoint[] endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null).ToArray();
        Dictionary<(Type Controller, string Method), ActionBaseline> expected = CreateControllerBaseline();
        VerifyControllerBaseline(endpoints, expected);
        await app.StartAsync();
        using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        foreach (Endpoint endpoint in endpoints)
        {
            ControllerActionDescriptor action = endpoint.Metadata.GetRequiredMetadata<ControllerActionDescriptor>();
            ActionBaseline baseline = expected[(action.ControllerTypeInfo.AsType(), action.MethodInfo.Name)];
            string path = "/" + baseline.Route.Replace("{version:apiVersion}", "1", StringComparison.Ordinal)
                .Replace("{node}", "node-a", StringComparison.Ordinal)
                .Replace("{name}", "fixture-vm", StringComparison.Ordinal)
                .Replace("{snapshotName}", "fixture-snap", StringComparison.Ordinal)
                .Replace("{backupId}", "fixture-backup", StringComparison.Ordinal)
                .Replace("{target}", "vdb", StringComparison.Ordinal)
                .Replace("{ruleId}", "fixture-rule", StringComparison.Ordinal)
                .Replace("{address}", "0000:03:00.0", StringComparison.Ordinal)
                .Replace("{vendorProduct}", "046d:c52b", StringComparison.Ordinal)
                .Replace("{id}", "fixture-id", StringComparison.Ordinal);
            HttpMethod method = new(baseline.Verb);
            await ExpectProbeAsync(client, method, path, null, baseline.Anonymous, probe, action);
            await ExpectProbeAsync(client, method, path, _unprivilegedToken, baseline.Anonymous || baseline.SelfService, probe, action);
            await ExpectProbeAsync(client, method, path, _adminToken, true, probe, action);
            if (baseline.Permission is not null)
            {
                // One exact permission isolates its policy; node routes remain scoped to node-a.
                bool allowed = !baseline.SuperAdmin && baseline.Permission != "access.manage";
                string token = _permissionTokenPrefix + baseline.Permission;
                await ExpectProbeAsync(client, method, path, token, allowed, probe, action);
                if (baseline.SuperAdmin)
                {
                    await ExpectProbeAsync(client, method, path, _restrictedAdminToken, false, probe, action);
                }

                if (baseline.Route.Contains("{node}", StringComparison.Ordinal))
                {
                    string outside = path.Replace("/clusters/node-a/", "/clusters/node-b/", StringComparison.Ordinal);
                    if (path.EndsWith("/clusters/node-a", StringComparison.Ordinal))
                    {
                        outside = path[..^"node-a".Length] + "node-b";
                    }

                    await ExpectProbeAsync(client, method, outside, token, false, probe, action);
                }
            }
        }

        await app.StopAsync();
    }

    private static void VerifyControllerBaseline(Endpoint[] endpoints, Dictionary<(Type Controller, string Method), ActionBaseline> expected)
    {
        Assert(expected.Count == 169 && expected.Keys.Select(key => key.Controller).Distinct().Count() == 22, "The frozen baseline must cover all 169 actions on 22 controllers.");
        Assert(expected.Values.Count(action => action.Permission is not null) == 157, "The baseline must retain all 157 ordinary permission declarations.");
        Assert(endpoints.Length == expected.Count, "Production MVC endpoints must exactly match the pre-migration selector count.");
        HashSet<(Type Controller, string Method)> seen = [];
        foreach (Endpoint endpoint in endpoints)
        {
            ControllerActionDescriptor action = endpoint.Metadata.GetRequiredMetadata<ControllerActionDescriptor>();
            (Type Controller, string Method) key = (action.ControllerTypeInfo.AsType(), action.MethodInfo.Name);
            string label = $"{key.Controller.Name}.{key.Method}";
            if (!expected.TryGetValue(key, out ActionBaseline? baseline))
            {
                throw new InvalidOperationException($"Unexpected production controller action: {label}.");
            }

            seen.Add(key);
            Assert(endpoint is RouteEndpoint route && route.RoutePattern.RawText?.Trim('/') == baseline.Route, $"{label}: preserve the exact route selector.");
            Assert(endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.SequenceEqual([baseline.Verb]), $"{label}: preserve the HTTP verb.");
            IReadOnlyList<AdminPermissionAttribute> permissions = endpoint.Metadata.GetOrderedMetadata<AdminPermissionAttribute>();
            Assert(permissions.Count == (baseline.Permission is null ? 0 : 1), $"{label}: preserve permission count without duplicates or implicit grants.");
            if (baseline.Permission is not null)
            {
                Assert(permissions[0].Permission == baseline.Permission, $"{label}: expected permission {baseline.Permission}.");
                Assert(permissions[0].Policy == AdminPermissionPolicy.Prefix + baseline.Permission, $"{label}: permission metadata must retain its middleware policy.");
                Assert(permissions[0].AuthenticationSchemes == AdminAuthenticationDefaults.Scheme, $"{label}: permission metadata must select Bearer authentication.");
            }

            Assert(endpoint.Metadata.GetOrderedMetadata<AdminSuperAdminAttribute>().Count == (baseline.SuperAdmin ? 1 : 0), $"{label}: preserve the independent builtin administrator boundary.");
            Assert(endpoint.Metadata.GetOrderedMetadata<AdminSelfServiceAttribute>().Count == (baseline.SelfService ? 1 : 0), $"{label}: preserve the exact self-service boundary.");
            Assert(endpoint.Metadata.GetOrderedMetadata<IAllowAnonymous>().Count == (baseline.Anonymous ? 1 : 0), $"{label}: preserve the exact anonymous boundary.");
            Assert(endpoint.Metadata.GetOrderedMetadata<ManagementMetadataOnlyAttribute>().Count == (baseline.MetadataOnly ? 1 : 0), $"{label}: preserve the maintenance exemption.");
            IReadOnlyList<IAuthorizeData> authorization = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert(authorization.Count == 1 + permissions.Count + (baseline.SuperAdmin ? 1 : 0), $"{label}: no authorization policy may be added or removed.");
            Assert(authorization.All(data => data.AuthenticationSchemes == AdminAuthenticationDefaults.Scheme && string.IsNullOrEmpty(data.Roles)), $"{label}: preserve Bearer authentication and policy-based grants.");
            Assert(authorization.Any(data => data.GetType() == typeof(AuthorizeAttribute) && data.Policy is null), $"{label}: retain inherited authenticated access.");
            Assert(!action.FilterDescriptors.Any(filter => filter.Filter is IAuthorizationFilter or IAsyncAuthorizationFilter), $"{label}: permissions must execute through AuthorizationMiddleware without a new authorization filter.");
        }

        Assert(seen.SetEquals(expected.Keys), "Every frozen CLR action must be present, with no accidental replacement by another selector.");
    }

    private static async Task ExpectProbeAsync(HttpClient client, HttpMethod method, string path, string? token, bool allowed, EndpointProbe probe, ControllerActionDescriptor action)
    {
        int before = probe.Invocations;
        HttpStatusCode status = allowed ? HttpStatusCode.OK : token is null ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
        using HttpResponseMessage response = await SendAsync(client, method, path, token);
        Assert(response.StatusCode == status, $"{method} {path}: expected {(int)status}, received {(int)response.StatusCode}.");
        Assert(probe.Invocations == before + (allowed ? 1 : 0), $"{method} {path}: denied requests must never execute the selected endpoint.");
        if (allowed)
        {
            string selected = action.ControllerTypeInfo.FullName + "." + action.MethodInfo.Name;
            Assert(await response.Content.ReadAsStringAsync() == selected, $"{method} {path}: authorization must reach the intended CLR action selector.");
        }
    }

    private static AdminEndpointPermissionCatalog CreateImageFixtureCatalog()
    {
        AdminEndpointPermissionCatalog catalog = new();
        catalog.For<ImagesController>()
            .Require(AdminPermissions.Images.Read, nameof(ImagesController.Versions), nameof(ImagesController.Version), nameof(ImagesController.Replicas))
            .Require(AdminPermissions.Images.Manage, nameof(ImagesController.CreateVersion), nameof(ImagesController.UpdateVersion))
            .Require(
                AdminPermissions.Images.Upload,
                nameof(ImagesController.ImageDirectory),
                nameof(ImagesController.RegisterPath),
                nameof(ImagesController.Upload),
                nameof(ImagesController.CancelUpload),
                nameof(ImagesController.ReconcileUpload),
                nameof(ImagesController.AbortUpload),
                nameof(ImagesController.RegisterExisting));
        return catalog;
    }

    public static async Task RunAsync()
    {
        VerifyInvalidDeclarations();
        await VerifyDefaultControllerPermissionsAsync(includeGuard: true);
        await VerifyDefaultControllerPermissionsAsync(includeGuard: false);
        await VerifyRoutingAndAuthorizationAsync();
        await VerifyAuthorizationWithoutGuardAsync();
        await VerifyInvalidActionsAsync();
        await DatabaseFixture.RunAsync("central endpoint permissions with image scopes", VerifyImageScopesAsync, control: true);
        Console.WriteLine("PASS endpoint permissions: complete controller baseline, real MVC selectors, middleware authorization, anonymous/self-service/superadmin boundaries, image scopes and default deny");
    }

    private static async Task VerifyRoutingAndAuthorizationAsync()
    {
        AdminEndpointPermissionCatalog catalog = CreateImageFixtureCatalog();
        catalog.For<PermissionFixtureController>().Require(AdminPermissions.Images.Read, nameof(PermissionFixtureController.Known));
        ReadFixture readFixture = new();
        await using WebApplication app = await CreateApplicationAsync(catalog, readFixture: readFixture);
        VerifyEndpointMetadata(app);
        await app.StartAsync();
        using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };

        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/versions", null, HttpStatusCode.Unauthorized);
        Assert(readFixture.Invocations == 0, "Anonymous requests must be challenged before MVC executes.");
        using HttpResponseMessage read = await SendAsync(client, HttpMethod.Get, _images + "/versions", _readerToken);
        Assert(read.StatusCode == HttpStatusCode.OK, "A reader must reach the actual ImagesController route.");
        using JsonDocument body = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        Assert(body.RootElement.GetProperty("actor").GetString() == "reader", "MVC must receive the identity populated by the actual Bearer handler.");

        int callsBeforeDenial = readFixture.Invocations;
        await ExpectStatusAsync(client, HttpMethod.Post, _images + "/versions", _readerToken, HttpStatusCode.Forbidden, new { });
        await ExpectStatusAsync(client, HttpMethod.Put, _images + "/versions/id", _readerToken, HttpStatusCode.Forbidden, new { enabled = false, revision = 1 });
        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/uploads/id", _readerToken, HttpStatusCode.Forbidden);
        Assert(readFixture.Invocations == callsBeforeDenial, "Permission denial must occur in authorization middleware before MVC filters and binding.");

        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/uploads/id", _uploaderToken, HttpStatusCode.OK);
        callsBeforeDenial = readFixture.Invocations;
        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/directory?node=node-a", _uploaderToken, HttpStatusCode.Forbidden);
        await ExpectStatusAsync(client, HttpMethod.Post, _images + "/pathregistrations", _uploaderToken, HttpStatusCode.Forbidden, new { });
        await ExpectStatusAsync(client, HttpMethod.Post, _images + "/uploads/existing", _uploaderToken, HttpStatusCode.Forbidden, new { });
        Assert(readFixture.Invocations == callsBeforeDenial, "The custom upload grant must not bypass any builtin administrator policy.");

        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/directory?node=node-b", _scopedAdminToken, HttpStatusCode.Forbidden);
        Assert(readFixture.Invocations == callsBeforeDenial + 1, "A scoped builtin administrator passes endpoint checks but must still satisfy the real image service policy.");

        foreach (string token in new[] { _readerToken, _adminToken })
        {
            await ExpectStatusAsync(client, HttpMethod.Get, _fixture + "/unknown", token, HttpStatusCode.Forbidden);
            await ExpectStatusAsync(client, HttpMethod.Get, _fixture + "/versions", token, HttpStatusCode.Forbidden);
        }

        foreach (string path in new[] { "/known", "/alias" })
        {
            await ExpectStatusAsync(client, HttpMethod.Get, _fixture + path, null, HttpStatusCode.Unauthorized);
            await ExpectStatusAsync(client, HttpMethod.Get, _fixture + path, _readerToken, HttpStatusCode.OK);
            await ExpectStatusAsync(client, HttpMethod.Get, _fixture + path, _uploaderToken, HttpStatusCode.Forbidden);
        }

        await ExpectStatusAsync(client, HttpMethod.Get, _fixture + "/absent", _adminToken, HttpStatusCode.NotFound);
        await app.StopAsync();
    }

    private static void VerifyEndpointMetadata(WebApplication app)
    {
        Endpoint[] endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).ToArray();
        Dictionary<string, string> expected = new(StringComparer.Ordinal)
        {
            [nameof(ImagesController.Versions)] = AdminPermissions.Images.Read,
            [nameof(ImagesController.Version)] = AdminPermissions.Images.Read,
            [nameof(ImagesController.Replicas)] = AdminPermissions.Images.Read,
            [nameof(ImagesController.CreateVersion)] = AdminPermissions.Images.Manage,
            [nameof(ImagesController.UpdateVersion)] = AdminPermissions.Images.Manage,
            [nameof(ImagesController.ImageDirectory)] = AdminPermissions.Images.Upload,
            [nameof(ImagesController.RegisterPath)] = AdminPermissions.Images.Upload,
            [nameof(ImagesController.Upload)] = AdminPermissions.Images.Upload,
            [nameof(ImagesController.CancelUpload)] = AdminPermissions.Images.Upload,
            [nameof(ImagesController.ReconcileUpload)] = AdminPermissions.Images.Upload,
            [nameof(ImagesController.AbortUpload)] = AdminPermissions.Images.Upload,
            [nameof(ImagesController.RegisterExisting)] = AdminPermissions.Images.Upload,
        };
        Endpoint[] imageEndpoints = endpoints.Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType() == typeof(ImagesController)).ToArray();
        Assert(imageEndpoints.Length == expected.Count, "Every image route must remain present in the real MVC endpoint collection.");
        foreach (Endpoint endpoint in imageEndpoints)
        {
            ControllerActionDescriptor action = endpoint.Metadata.GetRequiredMetadata<ControllerActionDescriptor>();
            Assert(endpoint.Metadata.GetOrderedMetadata<AdminPermissionAttribute>().Single().Permission == expected[action.MethodInfo.Name], "Each image selector must carry exactly its explicit permission.");
            bool superAdmin = action.MethodInfo.Name is nameof(ImagesController.ImageDirectory) or nameof(ImagesController.RegisterPath) or nameof(ImagesController.RegisterExisting);
            Assert((endpoint.Metadata.GetMetadata<AdminSuperAdminAttribute>() is not null) == superAdmin, "Existing builtin administrator restrictions must survive convention application.");
        }

        Endpoint[] aliases = endpoints.Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.MethodInfo.Name == nameof(PermissionFixtureController.Known)).ToArray();
        Assert(aliases.Length == 2 && aliases.All(endpoint => endpoint.Metadata.GetOrderedMetadata<AdminPermissionAttribute>().Single().Permission == AdminPermissions.Images.Read), "Every selector of an aliased CLR method must receive permission metadata.");
    }

    private static async Task VerifyAuthorizationWithoutGuardAsync()
    {
        ReadFixture readFixture = new();
        await using WebApplication app = await CreateApplicationAsync(CreateImageFixtureCatalog(), readFixture: readFixture, includeGuard: false);
        await app.StartAsync();
        using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/versions", null, HttpStatusCode.Unauthorized);
        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/versions", _readerToken, HttpStatusCode.OK);
        int invocations = readFixture.Invocations;
        await ExpectStatusAsync(client, HttpMethod.Post, _images + "/versions", _readerToken, HttpStatusCode.Forbidden, new { });
        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/versions", _uploaderToken, HttpStatusCode.Forbidden);
        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/directory?node=node-a", _uploaderToken, HttpStatusCode.Forbidden);
        Assert(readFixture.Invocations == invocations, "Without the default guard, endpoint permissions must still reject requests before MVC executes.");
        await app.StopAsync();
    }

    private static void VerifyInvalidDeclarations()
    {
        ExpectFailure<ArgumentException>(() => new AdminEndpointPermissionCatalog().For<ImagesController>().Require("images.typo", nameof(ImagesController.Versions)));
        ExpectFailure<ArgumentException>(() => new AdminEndpointPermissionCatalog().For<ImagesController>().Require(AdminPermissions.Images.Read));
        ExpectFailure<ArgumentException>(() => new AdminEndpointPermissionCatalog().For<ImagesController>().Require(AdminPermissions.Images.Read, " "));
        ExpectFailure<InvalidOperationException>(() => new AdminEndpointPermissionCatalog().For<ImagesController>()
            .Require(AdminPermissions.Images.Read, nameof(ImagesController.Versions), nameof(ImagesController.Versions)));
        foreach (string permission in new[] { AdminPermissions.Images.Read, AdminPermissions.Images.Manage })
        {
            AdminEndpointPermissionCatalog catalog = new();
            catalog.For<ImagesController>().Require(AdminPermissions.Images.Read, nameof(ImagesController.Versions));
            ExpectFailure<InvalidOperationException>(() => catalog.For<ImagesController>().Require(permission, nameof(ImagesController.Versions)));
        }
    }

    private static async Task VerifyInvalidActionsAsync()
    {
        foreach (string action in new[] { "Missing", nameof(PermissionFixtureController.NotAnAction), nameof(PermissionFixtureController.Overload), nameof(PermissionFixtureController.Anonymous), nameof(PermissionFixtureController.ConflictingPermission) })
        {
            AdminEndpointPermissionCatalog catalog = new();
            catalog.For<PermissionFixtureController>().Require(AdminPermissions.Images.Read, action);
            await ExpectInvalidApplicationAsync(catalog);
        }

        AdminEndpointPermissionCatalog missingController = new();
        missingController.For<ClustersController>().Require(AdminPermissions.Images.Read, "Missing");
        await ExpectInvalidApplicationAsync(missingController);
    }

    private static async Task ExpectInvalidApplicationAsync(AdminEndpointPermissionCatalog catalog)
    {
        WebApplication? app = null;
        try
        {
            app = await CreateApplicationAsync(catalog);
            _ = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).ToArray();
            await app.StartAsync();
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("administrator permission", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        finally
        {
            if (app is not null)
            {
                await app.DisposeAsync();
            }
        }

        throw new InvalidOperationException("Expected the invalid administrator permission declaration to reject application creation or startup.");
    }

    private static async Task VerifyImageScopesAsync(DatabaseFixture fixture)
    {
        ControlDatabase database = fixture.Control;
        AccessStore access = new(database, Options.Create(new AccessOptions { BootstrapUserName = "root", BootstrapPassword = _password }));
        await access.InitializeAsync();
        AdminLoginResult adminLogin = await access.LoginAsync("root", _password, "endpoint-bootstrap") ?? throw new InvalidOperationException("Expected bootstrap login.");
        AdminActor admin = adminLogin.Actor;
        ResourceStore resources = new(database, new EphemeralDataProtectionProvider(), Options.Create(new ClustersOptions()));
        await resources.InitializeAsync();
        NodeResource node = await resources.SaveNodeAsync(null, new NodeInput("endpoint-node", "Endpoint node", "https://127.0.0.1:1", null, null, true, false, false, "fixture-rpc-token"), admin, "endpoint-node", default);
        ImageArtifactStore store = new(database, access, resources, Options.Create(new ImageArtifactOptions()));
        await store.InitializeAsync();
        ImageVersion allowed = await store.CreateVersionAsync(new ImageVersionInput("Visible image", "linux", "x86_64", new string('a', 64), 1048576, 1073741824), admin, "endpoint-image");
        ImageVersion denied = await store.CreateVersionAsync(new ImageVersionInput("Hidden image", "linux", "x86_64", new string('b', 64), 1048576, 1073741824), admin, "endpoint-hidden");
        await access.CreateUserAsync(
            new CreateAdminUserInput("endpoint-reader", "Scoped reader", _password, "reader", true, false, [node.Name])
            {
                AllImageVersions = false,
                ImageVersionIds = [allowed.VersionId],
            },
            admin,
            "endpoint-reader");
        AdminLoginResult reader = await access.LoginAsync("endpoint-reader", _password, "endpoint-login") ?? throw new InvalidOperationException("Expected scoped reader login.");
        ImageManagementService images = new(store, resources, null!, NullLogger<ImageManagementService>.Instance);
        await using WebApplication app = await CreateApplicationAsync(CreateImageFixtureCatalog(), images, access);
        await app.StartAsync();
        using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, _images + "/versions?node=outside-node", reader.Token);
        Assert(response.StatusCode == HttpStatusCode.OK, "The actual image service must remain reachable for a scoped reader.");
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement[] versions = body.RootElement.GetProperty("data").EnumerateArray().ToArray();
        Assert(versions.Length == 1 && versions[0].GetProperty("versionId").GetString() == allowed.VersionId, "A query node must not replace service-side object and actor scope.");
        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/versions/" + denied.VersionId + "?node=" + node.Name, reader.Token, HttpStatusCode.Forbidden);
        await ExpectStatusAsync(client, HttpMethod.Post, _images + "/versions", reader.Token, HttpStatusCode.Forbidden, new { });
        await ExpectStatusAsync(client, HttpMethod.Get, _images + "/directory?node=outside-node", adminLogin.Token, HttpStatusCode.NotFound);
        await app.StopAsync();
    }

    private static async Task<WebApplication> CreateApplicationAsync(
        AdminEndpointPermissionCatalog catalog,
        ImageManagementService? images = null,
        IAdminSessionAuthenticator? authenticator = null,
        ReadFixture? readFixture = null,
        bool includeGuard = true,
        EndpointProbe? endpointProbe = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(AdminEndpointPermissionsRegressionTests).Assembly.GetName().Name,
            ContentRootPath = Path.GetTempPath(),
            EnvironmentName = Environments.Development,
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(images ?? new ImageManagementService(null!, null!, null!, NullLogger<ImageManagementService>.Instance));
        builder.Services.AddSingleton<IAdminSessionAuthenticator>(authenticator ?? new FixtureAuthenticator());
        builder.Services.AddSingleton<INodeRegistry, FixtureRegistry>();
        builder.Services.AddAuthentication(AdminAuthenticationDefaults.Scheme)
            .AddScheme<AuthenticationSchemeOptions, AdminBearerAuthenticationHandler>(AdminAuthenticationDefaults.Scheme, _ => { });
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, AdminAuthorizationPolicyProvider>();
        builder.Services.AddSingleton<IAuthorizationHandler, AdminPermissionAuthorizationHandler>();
        builder.Services.AddSingleton<IAuthorizationHandler, AdminSuperAdminAuthorizationHandler>();
        builder.Services.AddAuthorization();
        builder.Services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        }).AddMvc();
        builder.Services.AddControllers(options =>
        {
            options.Conventions.Add(new AdminEndpointPermissionConvention(catalog));
            if (readFixture is not null)
            {
                options.Filters.Add(readFixture);
            }
        }).AddApplicationPart(typeof(AdminControllerBase).Assembly)
            .ConfigureApplicationPartManager(manager =>
            {
                if (endpointProbe is null)
                {
                    manager.FeatureProviders.Add(new FixtureControllers());
                }
                else
                {
                    manager.FeatureProviders.Add(new ProductionControllers());
                }
            });
        WebApplication app = builder.Build();
        try
        {
            app.UseMiddleware<ApiResponseMiddleware>();
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            if (includeGuard)
            {
                app.UseMiddleware<AdminRequestGuardMiddleware>();
            }

            ControllerActionEndpointConventionBuilder endpoints = app.MapControllers();
            if (endpointProbe is not null)
            {
                // Keep real MVC metadata and middleware; authorized probes never activate host services.
                endpoints.Add(endpoint => endpoint.RequestDelegate = endpointProbe.InvokeAsync);
            }

            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? token, object? body = null)
    {
        using HttpRequestMessage request = new(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task ExpectStatusAsync(HttpClient client, HttpMethod method, string path, string? token, HttpStatusCode status, object? body = null)
    {
        using HttpResponseMessage response = await SendAsync(client, method, path, token, body);
        Assert(response.StatusCode == status, $"{method} {path}: expected {(int)status}, received {(int)response.StatusCode}.");
    }

    private static void ExpectFailure<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed record ActionBaseline(
        string Method,
        string? Permission,
        string Verb,
        string Route,
        bool SuperAdmin = false,
        bool SelfService = false,
        bool Anonymous = false,
        bool MetadataOnly = false);

    private sealed class EndpointProbe
    {
        public int Invocations { get; private set; }

        public Task InvokeAsync(HttpContext context)
        {
            Invocations++;
            ControllerActionDescriptor action = context.GetEndpoint()!.Metadata.GetRequiredMetadata<ControllerActionDescriptor>();
            return context.Response.WriteAsync(action.ControllerTypeInfo.FullName + "." + action.MethodInfo.Name);
        }
    }

    private sealed class ProductionControllers : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            foreach (TypeInfo controller in feature.Controllers.Where(controller => controller.Assembly != typeof(AdminControllerBase).Assembly).ToArray())
            {
                feature.Controllers.Remove(controller);
            }
        }
    }

    private sealed class FixtureControllers : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            feature.Controllers.Add(typeof(ImagesController).GetTypeInfo());
            feature.Controllers.Add(typeof(PermissionFixtureController).GetTypeInfo());
        }
    }

    private sealed class FixtureAuthenticator : IAdminSessionAuthenticator
    {
        public Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default)
        {
            AdminActor? actor = token switch
            {
                _adminToken => new("admin", "root", "Administrator", "administrator", true, []),
                _scopedAdminToken => new("scoped-admin", "scoped-root", "Scoped administrator", "administrator", false, ["node-a"]),
                _readerToken => new("reader", "reader", "Reader", "reader", false, ["node-a"]),
                _uploaderToken => new("uploader", "uploader", "Uploader", "custom:fixture", false, ["node-a"]) { Permissions = [AdminPermissions.Images.Upload] },
                _unprivilegedToken => new("unprivileged", "unprivileged", "Unprivileged", "custom:fixture", true, []) { Permissions = [] },
                _restrictedAdminToken => new("restricted-admin", "restricted-admin", "Restricted administrator", "administrator", true, []) { Permissions = [] },
                _ when token.StartsWith(_permissionTokenPrefix, StringComparison.Ordinal) && AdminPermissions.IsKnown(token[_permissionTokenPrefix.Length..])
                    => new("permission-actor", "permission-actor", "Single permission", "custom:fixture", AdminPermissions.IsGlobal(token[_permissionTokenPrefix.Length..]), ["node-a"])
                    {
                        Permissions = [token[_permissionTokenPrefix.Length..]],
                        AllIpPools = true,
                        AllImageVersions = true,
                    },
                _ => null,
            };
            return Task.FromResult(actor is null ? null : new AdminSessionAuthentication(actor, DateTimeOffset.UtcNow.AddHours(1), "fixture-hash"));
        }
    }

    private sealed class FixtureRegistry : INodeRegistry
    {
        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return [];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            connection = null;
            return false;
        }
    }

    // Supply read data after real middleware authorization; the database suite executes the real store.
    private sealed class ReadFixture : IAsyncActionFilter
    {
        public int Invocations { get; private set; }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            Invocations++;
            if (context.ActionDescriptor is ControllerActionDescriptor action && action.ControllerTypeInfo.AsType() == typeof(ImagesController)
                && action.MethodInfo.Name is nameof(ImagesController.Versions) or nameof(ImagesController.Version) or nameof(ImagesController.Replicas) or nameof(ImagesController.Upload))
            {
                context.Result = new JsonResult(new { actor = AdminIdentity.Require(context.HttpContext).Id });
                return;
            }

            await next();
        }
    }

    [ApiController]
    [ApiVersion("1.0")]
    [Route("/api/v{version:apiVersion}/admin/permissionfixture")]
    public sealed class PermissionFixtureController : AdminControllerBase
    {
        [HttpGet("known")]
        [HttpGet("alias")]
        [ActionName("Renamed")]
        public IActionResult Known()
        {
            return Ok();
        }

        [HttpGet("unknown")]
        public IActionResult Unknown()
        {
            return Ok();
        }

        [HttpGet("versions")]
        public IActionResult Versions()
        {
            return Ok();
        }

        [NonAction]
        public IActionResult NotAnAction()
        {
            return Ok();
        }

        [HttpGet("overload/{id:int}")]
        public IActionResult Overload(int id)
        {
            return Ok(id);
        }

        [HttpGet("overload/text/{id}")]
        public IActionResult Overload(string id)
        {
            return Ok(id);
        }

        [HttpGet("anonymous")]
        [AllowAnonymous]
        public IActionResult Anonymous()
        {
            return Ok();
        }

        [HttpGet("conflict")]
        [AdminPermission(AdminPermissions.Images.Manage)]
        public IActionResult ConflictingPermission()
        {
            return Ok();
        }
    }
}
