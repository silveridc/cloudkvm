using Cluster.Interface;
using Cluster.Persistence;
using System.Text;

namespace Cluster.Services;

public sealed class VmResourceLimitService(
    IVirshClient virshClient,
    IVmResourceLimitCommands commands,
    IVirtualMachineLockManager locks,
    IOptions<Models.Options.ProvisioningOptions> options,
    ILogger<VmResourceLimitService> logger,
    IFullAdoptionStore? fullAdoptionStore = null)
{
    public Task<VmResourceLimitSnapshot> GetAsync(string name, string expectedUuid, CancellationToken cancellationToken)
    {
        string uuid = ValidateIdentity(name, expectedUuid);
        return locks.RunAsync(
            name,
            async token =>
            {
                (_, VirshDomainXml definition) = await RequireDomainAsync(name, uuid, token);
                return VmResourceLimitXml.Read(definition.Xml);
            },
            cancellationToken);
    }

    public Task<VmResourceLimitResult> UpdateAsync(string name, string expectedUuid, VmResourceLimitUpdate update, CancellationToken cancellationToken)
    {
        string uuid = ValidateIdentity(name, expectedUuid);
        VmResourceLimitXml.Validate(update);
        return locks.RunAsync(
            name,
            async token =>
            {
                (VirshVirtualMachine domain, VirshDomainXml definition) = await RequireDomainAsync(name, uuid, token);
                VirtualMachineOwnership ownership = VirtualMachineOwnershipPolicy.GetOwnership(definition.Xml);
                if (ownership == VirtualMachineOwnership.ConfigurationOnly || domain.ConfigOnly)
                {
                    throw new InvalidOperationException("Configuration-only adoption does not permit device or resource limit changes.");
                }

                if (!string.Equals(update.Revision, VirtualMachineOwnershipPolicy.Fingerprint(definition.Xml), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("The persistent configuration revision changed.");
                }

                await VerifyAdoptionAsync(name, domain, definition.Xml, token);
                string updatedXml = VmResourceLimitXml.Mutate(definition.Xml, update);

                // Recheck the exact UUID and inactive XML immediately before defining.
                (_, VirshDomainXml current) = await RequireDomainAsync(name, uuid, token);
                if (!SameDefinition(definition.Xml, current.Xml))
                {
                    throw new InvalidOperationException("The virtual machine changed before persistence.");
                }

                await DefineAsync(updatedXml, token);

                // Once define succeeds, finish observing its result even if the caller disconnects.
                using CancellationTokenSource verification = new(TimeSpan.FromSeconds(30));
                (VirshVirtualMachine appliedDomain, VirshDomainXml applied) = await RequireDomainAsync(name, uuid, verification.Token);
                VmResourceLimitSnapshot snapshot = VmResourceLimitXml.Read(applied.Xml);
                if (!SameDefinition(updatedXml, applied.Xml))
                {
                    return new VmResourceLimitResult(snapshot, false, false, "The persistent configuration readback did not match; live application was skipped. Reload before retrying.");
                }

                if (appliedDomain.State == VirshVirtualMachineState.Shutoff)
                {
                    return new VmResourceLimitResult(snapshot, true, false, "The virtual machine is shut off; the limits apply on its next start.");
                }

                if (!update.ApplyLive)
                {
                    return new VmResourceLimitResult(snapshot, true, false, "Live application was not requested; the persistent limits apply after restart.");
                }

                List<string> failures = new();
                if (update.HasNetworkChange)
                {
                    VmResourceLimitUpdate networkUpdate = update with { DiskTarget = null, TotalBytesPerSecond = null, ReadBytesPerSecond = null, WriteBytesPerSecond = null, TotalIops = null, ReadIops = null, WriteIops = null, };
                    await TryApplyLiveAsync(name, uuid, applied.Xml, networkUpdate, failures, "interface", token);
                }

                if (update.HasDiskChange)
                {
                    await TryApplyLiveAsync(name, uuid, applied.Xml, update with { InterfaceMac = null, InboundMbps = null, OutboundMbps = null }, failures, "disk", token);
                }

                string message = failures.Count == 0 ? string.Empty
                : $"Persistent limits were verified, but live application could not be verified for: {string.Join(", ", failures)}. Limits may be partially applied; restart to apply the persistent configuration.";
                return new VmResourceLimitResult(snapshot, true, failures.Count == 0, message);
            },
            cancellationToken);
    }

    private async Task TryApplyLiveAsync(string name, string uuid, string persistentXml, VmResourceLimitUpdate update, List<string> failures, string device, CancellationToken token)
    {
        try
        {
            (VirshVirtualMachine domain, VirshDomainXml current) = await RequireDomainAsync(name, uuid, token);
            if (domain.State != VirshVirtualMachineState.Running || !SameDefinition(persistentXml, current.Xml))
            {
                throw new InvalidOperationException("The virtual machine state or persistent configuration changed.");
            }

            await VerifyAdoptionAsync(name, domain, current.Xml, token);
            VirshDomainXml live = await virshClient.DumpXmlAsync(uuid, inactive: false, token);
            RequireXmlIdentity(live.Xml, name, uuid);
            VmResourceLimitXml.RequireSameDevices(persistentXml, live.Xml, update);

            // Merge nulls with the live definition, preserving any live-only tuning.
            string liveUpdated = VmResourceLimitXml.Mutate(live.Xml, update);
            if (update.HasNetworkChange)
            {
                await commands.SetInterfaceResourceLimitsLiveAsync(
                    uuid,
                    update.InterfaceMac!,
                    update.InboundMbps.HasValue ? VmResourceLimitXml.ReadRate(liveUpdated, update.InterfaceMac!, "inbound") : null,
                    update.OutboundMbps.HasValue ? VmResourceLimitXml.ReadRate(liveUpdated, update.InterfaceMac!, "outbound") : null,
                    token);
            }
            else
            {
                VmDiskResourceLimit disk = VmResourceLimitXml.Read(liveUpdated).Disks.Single(item => item.DiskTarget == update.DiskTarget);
                await commands.SetDiskResourceLimitsLiveAsync(uuid, disk, token);
            }

            VirshDomainXml actual = await virshClient.DumpXmlAsync(uuid, inactive: false, token);
            RequireXmlIdentity(actual.Xml, name, uuid);
            VmResourceLimitXml.RequireSameDevices(persistentXml, actual.Xml, update);
            if (!VmResourceLimitXml.RequestedValuesMatch(liveUpdated, actual.Xml, update))
            {
                throw new InvalidOperationException("The live limit readback did not match.");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning(exception, "Unable to verify live {Device} limits for virtual machine {Uuid}.", device, uuid);
            failures.Add(device);
        }
    }

    private async Task<(VirshVirtualMachine Domain, VirshDomainXml Definition)> RequireDomainAsync(string name, string uuid, CancellationToken token)
    {
        VirshVirtualMachine domain = await virshClient.GetVirtualMachineAsync(uuid, token) ?? throw new VirtualMachineNotFoundException(name);
        if (domain.Name != name || !uuid.Equals(domain.Uuid, StringComparison.OrdinalIgnoreCase) || !domain.Persistent)
        {
            throw new InvalidOperationException("The persistent managed domain identity changed.");
        }

        VirshDomainXml definition = await virshClient.DumpXmlAsync(uuid, inactive: true, token);
        RequireXmlIdentity(definition.Xml, name, uuid);
        return (domain, definition);
    }

    private async Task VerifyAdoptionAsync(string name, VirshVirtualMachine domain, string xml, CancellationToken token)
    {
        if (VirtualMachineOwnershipPolicy.GetOwnership(xml) != VirtualMachineOwnership.AdoptedFull)
        {
            return;
        }

        string? live = domain.State == VirshVirtualMachineState.Shutoff ? null : (await virshClient.DumpXmlAsync(domain.Uuid, inactive: false, token)).Xml;
        FullAdoptionManifest manifest = await FullAdoptionSafety.VerifyAsync(name, domain, xml, live, fullAdoptionStore, virshClient, options.Value, requireActive: true, token);
        if (manifest.Status != "active")
        {
            throw new InvalidOperationException("The adoption lifecycle does not permit limit changes.");
        }
    }

    private static string ValidateIdentity(string name, string uuid)
    {
        if (!VirtualMachineConfigurationPolicy.IsNameValid(name) || uuid?.Length != 36 || !Guid.TryParseExact(uuid, "D", out Guid parsed) || parsed == Guid.Empty)
        {
            throw new ArgumentException("A valid virtual machine name and UUID are required.");
        }

        return parsed.ToString("D");
    }

    private static void RequireXmlIdentity(string xml, string name, string uuid)
    {
        VmResourceLimitSnapshot snapshot = VmResourceLimitXml.Read(xml);
        if (snapshot.Name != name || !uuid.Equals(snapshot.Uuid, StringComparison.OrdinalIgnoreCase)
            || VirtualMachineOwnershipPolicy.GetOwnership(xml) == VirtualMachineOwnership.None)
        {
            throw new InvalidOperationException("The managed XML identity changed.");
        }
    }

    private static bool SameDefinition(string expected, string actual)
    {
        return VirtualMachineOwnershipPolicy.GetOwnership(expected) == VirtualMachineOwnershipPolicy.GetOwnership(actual)
            && (VirtualMachineOwnershipPolicy.GetOwnership(expected) != VirtualMachineOwnership.AdoptedFull
                || VirtualMachineOwnershipPolicy.GetFullAdoptionMarker(expected) == VirtualMachineOwnershipPolicy.GetFullAdoptionMarker(actual))
            && VirtualMachineOwnershipPolicy.Fingerprint(expected) == VirtualMachineOwnershipPolicy.Fingerprint(actual);
    }

    private async Task DefineAsync(string xml, CancellationToken token)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("kvmcontrol-limits-");
        string file = Path.Combine(directory.FullName, "domain.xml");
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            await using (FileStream stream = new(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                await using StreamWriter writer = new(stream, new UTF8Encoding(false));
                await writer.WriteAsync(xml.AsMemory(), token);
            }

            await virshClient.DefineAsync(file, token);
        }
        finally
        {
            try
            {
                File.Delete(file);
                directory.Delete();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "Unable to remove the private resource limit staging files.");
            }
        }
    }
}
