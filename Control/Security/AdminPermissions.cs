namespace Control.Security;

public static partial class AdminPermissions
{
    public static class Access
    {
        public const string Manage = "access.manage";
    }

    public static class Audit
    {
        public const string Read = "audit.read";
    }

    public static class Nodes
    {
        public const string Read = "nodes.read";
    }

    public static class Inventory
    {
        public const string Read = "inventory.read";
    }

    public static class VirtualMachines
    {
        public const string Read = "vm.read";
        public const string Adopt = "vm.adopt";
        public const string Power = "vm.power";
        public const string Create = "vm.create";
        public const string Delete = "vm.delete";
        public const string Configure = "vm.configure";
        public const string Resize = "vm.resize";
        public const string Console = "vm.console";
        public const string MetadataWrite = "vm.metadata.write";
        public const string Credentials = "vm.credentials";
        public const string Rescue = "vm.rescue";
        public const string Reinstall = "vm.reinstall";
        public const string Snapshot = "vm.snapshot";
        public const string Backup = "vm.backup";
    }

    public static class Ipam
    {
        public const string Read = "ipam.read";
        public const string Manage = "ipam.manage";
    }

    public static class Network
    {
        public const string Read = "network.read";
        public const string BridgeCreate = "network.bridge.create";
        public const string BridgeDelete = "network.bridge.delete";
        public const string NatCreate = "network.nat.create";
        public const string NatDelete = "network.nat.delete";
    }

    public static class Operations
    {
        public const string Read = "operation.read";
    }

    public static class Resources
    {
        public const string Write = "resources.write";
    }

    public static class Images
    {
        public const string Read = "images.read";
        public const string Manage = "images.manage";
        public const string Upload = "images.upload";
        public const string Use = "images.use";
    }

    public static class Storage
    {
        public const string Read = "storage.read";
        public const string Manage = "storage.manage";
        public const string MountIso = "iso.mount";
    }

    public static class Security
    {
        public const string FirewallManage = "firewall.manage";
        public const string FloatingIpManage = "floatingip.manage";
        public const string BandwidthManage = "bandwidth.manage";
    }

    public static class HighAvailability
    {
        public const string Migrate = "vm.migrate";
        public const string Manage = "ha.manage";
    }

    public static class Passthrough
    {
        public const string Read = "passthrough.read";
        public const string Manage = "passthrough.manage";
    }

    public static class Alerts
    {
        public const string Read = "alerts.read";
        public const string Manage = "alerts.manage";
    }
}
