using Control.Controllers;

namespace Control.Security;

public sealed class AdminEndpointPermissionCatalog
{
    private readonly Dictionary<(Type Controller, string Action), string> _declarations = [];

    public ControllerPermissions<TController> For<TController>()
        where TController : ControllerBase
    {
        return new ControllerPermissions<TController>(this);
    }

    public static AdminEndpointPermissionCatalog CreateDefault()
    {
        AdminEndpointPermissionCatalog catalog = new();
        catalog.For<AccessController>()
            .Require(
                AdminPermissions.Access.Manage,
                nameof(AccessController.ListUsers),
                nameof(AccessController.GetUser),
                nameof(AccessController.CreateUser),
                nameof(AccessController.UpdateUser),
                nameof(AccessController.DeleteUser),
                nameof(AccessController.ListRoles),
                nameof(AccessController.GetRole),
                nameof(AccessController.CreateRole),
                nameof(AccessController.UpdateRole),
                nameof(AccessController.DeleteRole))
            .Require(AdminPermissions.Audit.Read, nameof(AccessController.ListAudit));

        catalog.For<AgentCapabilitiesController>()
            .Require(AdminPermissions.Nodes.Read, nameof(AgentCapabilitiesController.GetCapabilities));

        catalog.For<ClustersController>()
            .Require(AdminPermissions.Nodes.Read, nameof(ClustersController.ListClusters), nameof(ClustersController.GetHostStatus))
            .Require(AdminPermissions.Inventory.Read, nameof(ClustersController.GetInventory))
            .Require(
                AdminPermissions.VirtualMachines.Read,
                nameof(ClustersController.ListVirtualMachines),
                nameof(ClustersController.GetVirtualMachine),
                nameof(ClustersController.GetVirtualMachineConfig))
            .Require(
                AdminPermissions.VirtualMachines.Adopt,
                nameof(ClustersController.ListAdoptionCandidates),
                nameof(ClustersController.GetAdoptionPreview),
                nameof(ClustersController.AdoptExistingVirtualMachine))
            .Require(AdminPermissions.VirtualMachines.Power, nameof(ClustersController.ChangePowerState))
            .Require(AdminPermissions.VirtualMachines.Create, nameof(ClustersController.CreateVirtualMachine))
            .Require(AdminPermissions.VirtualMachines.Delete, nameof(ClustersController.DeleteVirtualMachine))
            .Require(AdminPermissions.VirtualMachines.Configure, nameof(ClustersController.UpdateVirtualMachineConfig))
            .Require(AdminPermissions.VirtualMachines.Resize, nameof(ClustersController.ResizeVirtualMachineDisk))
            .Require(AdminPermissions.VirtualMachines.Console, nameof(ClustersController.OpenVncConsole));

        catalog.For<HostDiagnosticsController>()
            .Require(AdminPermissions.Inventory.Read, nameof(HostDiagnosticsController.Get));

        catalog.For<IpamController>()
            .Require(
                AdminPermissions.Ipam.Read,
                nameof(IpamController.Pools),
                nameof(IpamController.Pool),
                nameof(IpamController.Addresses),
                nameof(IpamController.Bindings),
                nameof(IpamController.Binding))
            .Require(
                AdminPermissions.Ipam.Manage,
                nameof(IpamController.CreatePool),
                nameof(IpamController.UpdatePool),
                nameof(IpamController.DeletePool),
                nameof(IpamController.RegisterAddresses),
                nameof(IpamController.DeleteAddress));

        catalog.For<MetricsHistoryController>()
            .Require(AdminPermissions.VirtualMachines.Read, nameof(MetricsHistoryController.GetHistory));

        catalog.For<NetworksController>()
            .Require(AdminPermissions.Network.Read, nameof(NetworksController.ListBridges), nameof(NetworksController.ListNatRules))
            .Require(AdminPermissions.Network.BridgeCreate, nameof(NetworksController.CreateBridge))
            .Require(AdminPermissions.Network.BridgeDelete, nameof(NetworksController.DeleteBridge))
            .Require(AdminPermissions.Network.NatCreate, nameof(NetworksController.CreateNatRule))
            .Require(AdminPermissions.Network.NatDelete, nameof(NetworksController.DeleteNatRule));

        catalog.For<OperationsController>()
            .Require(
                AdminPermissions.Operations.Read,
                nameof(OperationsController.Cancel),
                nameof(OperationsController.List),
                nameof(OperationsController.Page),
                nameof(OperationsController.Pending),
                nameof(OperationsController.Get));

        catalog.For<OperationsEnhancedController>()
            .Require(
                AdminPermissions.Alerts.Read,
                nameof(OperationsEnhancedController.ListAlertRules),
                nameof(OperationsEnhancedController.ListAlertEvents))
            .Require(
                AdminPermissions.Alerts.Manage,
                nameof(OperationsEnhancedController.CreateAlertRule),
                nameof(OperationsEnhancedController.DeleteAlertRule));

        catalog.For<ProvisioningController>()
            .Require(AdminPermissions.VirtualMachines.Read, nameof(ProvisioningController.Get), nameof(ProvisioningController.Reconcile))
            .Require(AdminPermissions.VirtualMachines.Create, nameof(ProvisioningController.Terminate));

        catalog.For<ResourcesController>()
            .Require(
                AdminPermissions.Nodes.Read,
                nameof(ResourcesController.Regions),
                nameof(ResourcesController.Region),
                nameof(ResourcesController.Groups),
                nameof(ResourcesController.Group),
                nameof(ResourcesController.Nodes),
                nameof(ResourcesController.Node),
                nameof(ResourcesController.Check))
            .Require(
                AdminPermissions.Resources.Write,
                nameof(ResourcesController.CreateRegion),
                nameof(ResourcesController.UpdateRegion),
                nameof(ResourcesController.DeleteRegion),
                nameof(ResourcesController.CreateGroup),
                nameof(ResourcesController.UpdateGroup),
                nameof(ResourcesController.DeleteGroup),
                nameof(ResourcesController.CreateNode),
                nameof(ResourcesController.UpdateNode),
                nameof(ResourcesController.DeleteNode),
                nameof(ResourcesController.CreateImage),
                nameof(ResourcesController.UpdateImage),
                nameof(ResourcesController.DeleteImage))
            .Require(AdminPermissions.Inventory.Read, nameof(ResourcesController.Images), nameof(ResourcesController.Image));

        catalog.For<VirtualMachineMetadataController>()
            .Require(AdminPermissions.VirtualMachines.MetadataWrite, nameof(VirtualMachineMetadataController.Save));

        catalog.For<VmLifecycleController>()
            .Require(AdminPermissions.VirtualMachines.Credentials, nameof(VmLifecycleController.ResetCredentials))
            .Require(
                AdminPermissions.VirtualMachines.Read,
                nameof(VmLifecycleController.GetRescueMode),
                nameof(VmLifecycleController.ListRecycleBin),
                nameof(VmLifecycleController.GetRecycleBinItem),
                nameof(VmLifecycleController.GetHardwareOptions))
            .Require(AdminPermissions.VirtualMachines.Rescue, nameof(VmLifecycleController.SetRescueMode))
            .Require(AdminPermissions.VirtualMachines.Reinstall, nameof(VmLifecycleController.Reinstall))
            .Require(
                AdminPermissions.VirtualMachines.Configure,
                nameof(VmLifecycleController.ConvertToTemplate),
                nameof(VmLifecycleController.UpdateHardwareOptions),
                nameof(VmLifecycleController.UpdateCloudInit))
            .Require(AdminPermissions.VirtualMachines.Create, nameof(VmLifecycleController.Clone))
            .Require(
                AdminPermissions.VirtualMachines.Delete,
                nameof(VmLifecycleController.Recycle),
                nameof(VmLifecycleController.Restore),
                nameof(VmLifecycleController.Purge));

        catalog.For<VmNetworkController>()
            .Require(AdminPermissions.VirtualMachines.Read, nameof(VmNetworkController.Get));

        catalog.For<VmOperationsController>()
            .Require(AdminPermissions.VirtualMachines.Read, nameof(VmOperationsController.GetPolicy))
            .Require(AdminPermissions.VirtualMachines.Configure, nameof(VmOperationsController.UpdatePolicy))
            .Require(AdminPermissions.VirtualMachines.Power, nameof(VmOperationsController.BatchPower));

        catalog.For<StorageController>()
            .Require(
                AdminPermissions.Storage.Read,
                nameof(StorageController.ListPools),
                nameof(StorageController.ListIsos))
            .Require(
                AdminPermissions.VirtualMachines.Read,
                nameof(StorageController.GetMedia),
                nameof(StorageController.ListDataDisks))
            .Require(
                AdminPermissions.Storage.MountIso,
                nameof(StorageController.MountIso),
                nameof(StorageController.EjectIso))
            .Require(
                AdminPermissions.Storage.Manage,
                nameof(StorageController.CreateDataDisk),
                nameof(StorageController.ResizeDataDisk),
                nameof(StorageController.DetachDataDisk));

        catalog.For<NetworkSecurityController>()
            .Require(
                AdminPermissions.Network.Read,
                nameof(NetworkSecurityController.ListFirewallRules),
                nameof(NetworkSecurityController.ListFloatingIps),
                nameof(NetworkSecurityController.ListBandwidthTemplates))
            .Require(
                AdminPermissions.Security.FirewallManage,
                nameof(NetworkSecurityController.AddFirewallRule),
                nameof(NetworkSecurityController.DeleteFirewallRule))
            .Require(
                AdminPermissions.Security.FloatingIpManage,
                nameof(NetworkSecurityController.CreateFloatingIp),
                nameof(NetworkSecurityController.BindFloatingIp),
                nameof(NetworkSecurityController.UnbindFloatingIp),
                nameof(NetworkSecurityController.DeleteFloatingIp))
            .Require(
                AdminPermissions.Security.BandwidthManage,
                nameof(NetworkSecurityController.CreateBandwidthTemplate),
                nameof(NetworkSecurityController.DeleteBandwidthTemplate));

        catalog.For<HighAvailabilityController>()
            .Require(
                AdminPermissions.HighAvailability.Migrate,
                nameof(HighAvailabilityController.PreflightMigration),
                nameof(HighAvailabilityController.Migrate))
            .Require(
                AdminPermissions.VirtualMachines.Read,
                nameof(HighAvailabilityController.ListHaPolicies),
                nameof(HighAvailabilityController.ListReplications))
            .Require(
                AdminPermissions.HighAvailability.Manage,
                nameof(HighAvailabilityController.UpsertHaPolicy),
                nameof(HighAvailabilityController.DeleteHaPolicy),
                nameof(HighAvailabilityController.CreateReplication),
                nameof(HighAvailabilityController.DeleteReplication));

        catalog.For<PassthroughController>()
            .Require(
                AdminPermissions.Passthrough.Read,
                nameof(PassthroughController.ListPciDevices),
                nameof(PassthroughController.ListUsbDevices))
            .Require(AdminPermissions.VirtualMachines.Read, nameof(PassthroughController.GetVmPassthrough))
            .Require(
                AdminPermissions.Passthrough.Manage,
                nameof(PassthroughController.AttachPci),
                nameof(PassthroughController.DetachPci),
                nameof(PassthroughController.AttachUsb),
                nameof(PassthroughController.DetachUsb));

        catalog.For<VmProtectionController>()
            .Require(
                AdminPermissions.VirtualMachines.Read,
                nameof(VmProtectionController.ListSnapshots),
                nameof(VmProtectionController.ListBackups),
                nameof(VmProtectionController.GetBackupPolicy))
            .Require(
                AdminPermissions.VirtualMachines.Snapshot,
                nameof(VmProtectionController.CreateSnapshot),
                nameof(VmProtectionController.RevertSnapshot),
                nameof(VmProtectionController.DeleteSnapshot))
            .Require(
                AdminPermissions.VirtualMachines.Backup,
                nameof(VmProtectionController.CreateBackup),
                nameof(VmProtectionController.RestoreBackup),
                nameof(VmProtectionController.DeleteBackup),
                nameof(VmProtectionController.UpsertBackupPolicy),
                nameof(VmProtectionController.DeleteBackupPolicy));

        catalog.For<VmResourceLimitsController>()
            .Require(AdminPermissions.VirtualMachines.Read, nameof(VmResourceLimitsController.Get))
            .Require(AdminPermissions.VirtualMachines.Configure, nameof(VmResourceLimitsController.Update));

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

    internal IReadOnlyDictionary<(Type Controller, string Action), string> Snapshot()
    {
        return new Dictionary<(Type Controller, string Action), string>(_declarations);
    }

    private void Require(Type controller, string permission, string[] actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (string.IsNullOrWhiteSpace(permission) || !AdminPermissions.IsKnown(permission))
        {
            throw new ArgumentException($"Unknown administrator permission '{permission}'.", nameof(permission));
        }

        if (actions.Length == 0 || actions.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Specify at least one CLR action method name.", nameof(actions));
        }

        foreach (string action in actions)
        {
            if (_declarations.ContainsKey((controller, action)))
            {
                throw new InvalidOperationException($"Administrator permission for {controller.Name}.{action} is declared more than once.");
            }
        }

        if (actions.Distinct(StringComparer.Ordinal).Count() != actions.Length)
        {
            throw new InvalidOperationException($"Duplicate administrator action declaration for {controller.Name}.");
        }

        foreach (string action in actions)
        {
            _declarations.Add((controller, action), permission);
        }
    }

    public sealed class ControllerPermissions<TController>(AdminEndpointPermissionCatalog catalog)
        where TController : ControllerBase
    {
        public ControllerPermissions<TController> Require(string permission, params string[] actions)
        {
            catalog.Require(typeof(TController), permission, actions);
            return this;
        }
    }
}
