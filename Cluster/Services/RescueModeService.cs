using Cluster.Interface;
using System.Text;

namespace Cluster.Services;

public sealed record RescueModeResult(string Name, string Uuid, bool Enabled, string IsoPath, bool Rebooted);

public sealed class RescueModeService(
    IVirshClient virsh,
    IVirtualMachineLockManager locks,
    IOptions<Models.Options.ProvisioningOptions> provisioningOptions)
{
    public async Task<RescueModeResult> GetAsync(string name, string expectedUuid, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await locks.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireEligibleDomainAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virsh.DumpXmlAsync(canonicalUuid, inactive: true, token);
                RescueModeState state = RescueModeXml.Read(inactive.Xml, vm.Name, vm.Uuid);
                return new RescueModeResult(vm.Name, vm.Uuid, state.Enabled, state.IsoPath, false);
            },
            cancellationToken);
    }

    public async Task<RescueModeResult> SetAsync(string name, string expectedUuid, bool enable, bool reboot, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await locks.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireEligibleDomainAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virsh.DumpXmlAsync(canonicalUuid, inactive: true, token);
                RescueModeState current = RescueModeXml.Read(inactive.Xml, vm.Name, vm.Uuid);

                if (current.Enabled == enable)
                {
                    return new RescueModeResult(vm.Name, vm.Uuid, current.Enabled, current.IsoPath, false);
                }

                string updatedXml;
                if (enable)
                {
                    string isoPath = ResolveRescueIsoPath(provisioningOptions.Value.RescueIsoPath);
                    updatedXml = RescueModeXml.Enter(inactive.Xml, vm.Name, vm.Uuid, isoPath);
                }
                else
                {
                    updatedXml = RescueModeXml.Exit(inactive.Xml, vm.Name, vm.Uuid);
                }

                await DefineXmlAsync(updatedXml, token);
                VirshDomainXml verify = await virsh.DumpXmlAsync(canonicalUuid, inactive: true, token);
                RescueModeState after = RescueModeXml.Read(verify.Xml, vm.Name, vm.Uuid);
                if (after.Enabled != enable)
                {
                    throw new InvalidOperationException("The persistent rescue mode state could not be confirmed after define.");
                }

                bool rebooted = false;
                if (reboot && vm.State != VirshVirtualMachineState.Shutoff)
                {
                    // Inactive CDROM and boot-order changes only take effect on a cold start.
                    await virsh.ChangePowerStateAsync(canonicalUuid, VirshPowerAction.ForceOff, token);
                    await virsh.ChangePowerStateAsync(canonicalUuid, VirshPowerAction.Start, token);
                    rebooted = true;
                }

                return new RescueModeResult(vm.Name, vm.Uuid, after.Enabled, after.IsoPath, rebooted);
            },
            cancellationToken);
    }

    internal static string ResolveRescueIsoPath(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            throw new InvalidOperationException("Provisioning:RescueIsoPath is not configured on this node.");
        }

        string fullPath = Path.GetFullPath(configuredPath);
        FileInfo info = new(fullPath);
        if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("The configured rescue ISO is missing or not an ordinary file.");
        }

        return fullPath;
    }

    private async Task<VirshVirtualMachine> RequireEligibleDomainAsync(string name, string uuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine vm = await virsh.GetVirtualMachineAsync(uuid, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (vm.Name != name || !string.Equals(vm.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The managed virtual machine identity changed.");
        }

        if (vm.ConfigOnly)
        {
            throw new InvalidOperationException("Rescue mode is not permitted for configuration-only adopted virtual machines.");
        }

        return vm;
    }

    private async Task DefineXmlAsync(string xml, CancellationToken cancellationToken)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"kvmcontrol-rescue-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(tempPath, xml, new UTF8Encoding(false), cancellationToken);
            VirtualMachineProvisioner.SetFilePermissions(tempPath);
            await virsh.DefineAsync(tempPath, cancellationToken);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
