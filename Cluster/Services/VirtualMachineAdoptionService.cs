using Cluster.Interface;
using Cluster.Models.Options;
using Cluster.Persistence;
using System.Text.RegularExpressions;

namespace Cluster.Services;

public sealed record VirtualMachineAdoptionCandidate(VirshVirtualMachine VirtualMachine, bool Eligible, string Reason);

public sealed record VirtualMachineAdoptionPreview(
    VirtualMachineAdoptionCandidate Candidate,
    string ConfigurationFingerprint,
    uint PersistentVirtualCpuCount,
    ulong PersistentMemoryMiB,
    bool FullEligible = false,
    string FullReason = "Full-adoption safety has not been checked.",
    string StorageFingerprint = "",
    IReadOnlyList<VirtualMachineAdoptionStorageResource>? Storage = null);

// Configuration-only adoption owns only domain configuration; full adoption separately records exact safe files.
public sealed class VirtualMachineAdoptionService(
    IOptions<ProvisioningOptions> options,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    IFullAdoptionStore? fullAdoptionStore = null)
{
    public bool Enabled => options.Value.AllowExistingVirtualMachineAdoption;

    public async Task<IReadOnlyList<VirtualMachineAdoptionCandidate>> ListCandidatesAsync(CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return [];
        }

        IReadOnlyList<string> names = await virshClient.ListDomainNamesAsync(cancellationToken);
        List<VirtualMachineAdoptionCandidate> candidates = new();
        foreach (string name in names)
        {
            if (!VirtualMachineConfigurationPolicy.IsNameValid(name))
            {
                continue;
            }

            VirshVirtualMachine? domain = await virshClient.GetDomainAsync(name, cancellationToken);
            if (domain is null)
            {
                continue;
            }

            if (!domain.Persistent)
            {
                candidates.Add(new VirtualMachineAdoptionCandidate(domain, false, "Only persistent virtual machines can be adopted."));
                continue;
            }

            try
            {
                (VirtualMachineAdoptionCandidate candidate, _) = await InspectAsync(name, cancellationToken);
                candidates.Add(candidate);
            }
            catch (InvalidOperationException)
            {
                candidates.Add(new VirtualMachineAdoptionCandidate(domain, false, "The persistent configuration could not be safely inspected."));
            }
            catch (VirshCommandException)
            {
                candidates.Add(new VirtualMachineAdoptionCandidate(domain, false, "The persistent configuration is unavailable."));
            }
        }

        return candidates;
    }

    public async Task<VirtualMachineAdoptionPreview> GetPreviewAsync(string name, CancellationToken cancellationToken)
    {
        RequireEnabled();
        ValidateName(name);
        return await lockManager.RunAsync(
            name,
            async _ =>
            {
                (VirtualMachineAdoptionCandidate candidate, VirshDomainXml definition) = await InspectAsync(name, cancellationToken);
                if (!candidate.Eligible)
                {
                    throw new InvalidOperationException(candidate.Reason);
                }

                (IReadOnlyList<FullAdoptionResource> resources, IReadOnlyList<VirtualMachineAdoptionStorageResource> display) = await FullAdoptionSafety.InspectAsync(
                    definition.Definition,
                    options.Value.BaseImageDirectory,
                    virshClient,
                    cancellationToken);
                string storageFingerprint = FullAdoptionSafety.Fingerprint(resources);
                FullAdoptionResource[] managed = resources.Where(resource => resource.Managed).ToArray();
                VirshDomainDefinition? liveDefinition = candidate.VirtualMachine.State == VirshVirtualMachineState.Shutoff
                    ? null
                    : (await virshClient.DumpXmlAsync(name, inactive: false, cancellationToken)).Definition;
                bool sameLiveStorage = liveDefinition is null
                    || (string.Equals(liveDefinition.Uuid, definition.Definition.Uuid, StringComparison.OrdinalIgnoreCase)
                        && FullAdoptionSafety.StoragePathsMatch(liveDefinition, resources));
                string snapshotReason = fullAdoptionStore is null
                    ? string.Empty
                    : await GetFullAdoptionSnapshotReasonAsync(candidate.VirtualMachine.Uuid, cancellationToken);
                bool fullEligible = fullAdoptionStore is not null && managed.Length > 0 && sameLiveStorage && snapshotReason.Length == 0;
                string fullReason = snapshotReason.Length > 0
                    ? snapshotReason
                    : !sameLiveStorage
                        ? "Live and persistent storage differ; shut down or reconcile the guest before full adoption."
                        : fullAdoptionStore is null
                            ? "Durable full-adoption storage is unavailable on this node."
                            : fullEligible
                                ? resources.Any(resource => !resource.Managed) ? "Some unsupported or shared storage is retained and will not be owned." : string.Empty
                                : "No storage file passed the exclusive regular-file ownership checks; configuration-only adoption remains available.";
                return new VirtualMachineAdoptionPreview(
                    candidate,
                    VirtualMachineOwnershipPolicy.Fingerprint(definition.Xml),
                    definition.Definition.VirtualCpuCount,
                    definition.Definition.MaximumMemoryKiB / 1024,
                    fullEligible,
                    fullReason,
                    storageFingerprint,
                    display);
            },
            cancellationToken);
    }

    public async Task<VirshVirtualMachine> AdoptAsync(
        string name,
        string uuid,
        string configurationFingerprint,
        CancellationToken cancellationToken,
        bool full = false,
        string? storageFingerprint = null)
    {
        RequireEnabled();
        ValidateName(name);
        if (!Guid.TryParse(uuid, out Guid expectedUuid) || expectedUuid == Guid.Empty
            || !Regex.IsMatch(configurationFingerprint, "\\A[0-9a-fA-F]{64}\\z", RegexOptions.CultureInvariant))
        {
            throw new ArgumentException("A UUID and SHA-256 configuration fingerprint are required.");
        }

        if (full && (fullAdoptionStore is null || string.IsNullOrWhiteSpace(storageFingerprint)
            || !Regex.IsMatch(storageFingerprint, "\\A[0-9a-fA-F]{64}\\z", RegexOptions.CultureInvariant)))
        {
            throw new InvalidOperationException("Full adoption requires durable manifest storage and a current storage fingerprint.");
        }

        configurationFingerprint = configurationFingerprint.ToLowerInvariant();
        return await lockManager.RunAsync(
            name,
            async _ =>
            {
                (VirtualMachineAdoptionCandidate candidate, VirshDomainXml definition) = await InspectAsync(name, cancellationToken);
                if (!Guid.TryParse(candidate.VirtualMachine.Uuid, out Guid currentUuid) || currentUuid != expectedUuid
                    || !string.Equals(VirtualMachineOwnershipPolicy.Fingerprint(definition.Xml), configurationFingerprint, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The virtual machine identity or configuration changed. Request a new preview.");
                }

                VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(name, cancellationToken);
                if (ownership == VirtualMachineOwnership.ConfigurationOnly && !full)
                {
                    return await virshClient.GetVirtualMachineAsync(name, cancellationToken)
                        ?? throw new InvalidOperationException("The adopted virtual machine ownership could not be verified.");
                }

                if (ownership == VirtualMachineOwnership.ConfigurationOnly && full)
                {
                    (VirtualMachineAdoptionCandidate recheckedUpgrade, VirshDomainXml latestUpgrade) = await InspectAsync(name, cancellationToken);
                    if (!recheckedUpgrade.Eligible || !string.Equals(VirtualMachineOwnershipPolicy.Fingerprint(latestUpgrade.Xml), configurationFingerprint, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("The virtual machine configuration changed. Request a new preview.");
                    }

                    await AdoptFullAsync(name, uuid, currentUuid, configurationFingerprint, storageFingerprint, candidate, latestUpgrade, cancellationToken);
                    return await virshClient.GetVirtualMachineAsync(name, cancellationToken)
                        ?? throw new InvalidOperationException("The full-adopted virtual machine could not be verified.");
                }

                if (ownership == VirtualMachineOwnership.AdoptedFull)
                {
                    if (!full || fullAdoptionStore is null)
                    {
                        throw new InvalidOperationException("The virtual machine already has full ownership.");
                    }

                    FullAdoptionManifest existingManifest = await FullAdoptionSafety.VerifyAsync(
                        name,
                        candidate.VirtualMachine,
                        definition.Xml,
                        candidate.VirtualMachine.State == VirshVirtualMachineState.Shutoff ? null : (await virshClient.DumpXmlAsync(name, inactive: false, cancellationToken)).Xml,
                        fullAdoptionStore,
                        virshClient,
                        options.Value,
                        requireActive: false,
                        cancellationToken);
                    if (!string.Equals(existingManifest.StorageFingerprint, storageFingerprint, StringComparison.OrdinalIgnoreCase)
                        || existingManifest.Status is not ("prepared" or "active"))
                    {
                        throw new InvalidOperationException("The supplied storage fingerprint or adoption lifecycle is stale.");
                    }

                    if (existingManifest.Status == "prepared")
                    {
                        await fullAdoptionStore.SetStatusAsync(existingManifest.Uuid, existingManifest.AdoptionId, "prepared", "active", cancellationToken);
                    }

                    return await virshClient.GetVirtualMachineAsync(name, cancellationToken)
                        ?? throw new InvalidOperationException("The full-adopted virtual machine could not be verified.");
                }

                if (ownership != VirtualMachineOwnership.ConfigurationOnly && (!candidate.Eligible || ownership != VirtualMachineOwnership.None))
                {
                    throw new InvalidOperationException("This virtual machine cannot be adopted.");
                }

                if (full)
                {
                    await AdoptFullAsync(name, uuid, currentUuid, configurationFingerprint, storageFingerprint, candidate, definition, cancellationToken);
                    return await virshClient.GetVirtualMachineAsync(name, cancellationToken)
                        ?? throw new InvalidOperationException("The full-adopted virtual machine could not be verified.");
                }

                if (!candidate.Eligible || ownership != VirtualMachineOwnership.None)
                {
                    throw new InvalidOperationException("This virtual machine cannot be adopted.");
                }

                (VirtualMachineAdoptionCandidate rechecked, VirshDomainXml latest) = await InspectAsync(name, cancellationToken);
                if (!rechecked.Eligible || !string.Equals(latest.Definition.Uuid, definition.Definition.Uuid, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(VirtualMachineOwnershipPolicy.Fingerprint(latest.Xml), configurationFingerprint, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The virtual machine configuration changed. Request a new preview.");
                }

                await virshClient.SetConfigurationOnlyMetadataAsync(name, currentUuid.ToString(), cancellationToken);
                VirshDomainXml applied = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
                VirshVirtualMachine? refreshed = await virshClient.GetDomainAsync(name, cancellationToken);
                if (refreshed is null || !refreshed.Persistent || !string.Equals(refreshed.Uuid, uuid, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(applied.Definition.Uuid, uuid, StringComparison.OrdinalIgnoreCase)
                    || VirtualMachineOwnershipPolicy.GetOwnership(applied.Xml) != VirtualMachineOwnership.ConfigurationOnly
                    || await virshClient.GetOwnershipAsync(name, cancellationToken) != VirtualMachineOwnership.ConfigurationOnly
                    || !string.Equals(VirtualMachineOwnershipPolicy.Fingerprint(applied.Xml), configurationFingerprint, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The adoption result could not be safely verified.");
                }

                return refreshed with { ConfigOnly = true };
            },
            cancellationToken);
    }

    private async Task AdoptFullAsync(
        string name,
        string uuid,
        Guid expectedUuid,
        string configurationFingerprint,
        string? storageFingerprint,
        VirtualMachineAdoptionCandidate candidate,
        VirshDomainXml definition,
        CancellationToken cancellationToken)
    {
        if (fullAdoptionStore is null || string.IsNullOrWhiteSpace(storageFingerprint)
            || !Regex.IsMatch(storageFingerprint, "\\A[0-9a-fA-F]{64}\\z", RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("Full adoption requires a preview storage fingerprint and durable manifest storage.");
        }

        if (await virshClient.HasDomainSnapshotsAsync(expectedUuid.ToString(), cancellationToken))
        {
            throw new InvalidOperationException("Libvirt domain snapshots prevent full adoption; configuration-only adoption remains available.");
        }

        (IReadOnlyList<FullAdoptionResource> resources, _) = await FullAdoptionSafety.InspectAsync(
            definition.Definition,
            options.Value.BaseImageDirectory,
            virshClient,
            cancellationToken);
        string actualFingerprint = FullAdoptionSafety.Fingerprint(resources);
        if (!string.Equals(actualFingerprint, storageFingerprint, StringComparison.OrdinalIgnoreCase)
            || !resources.Any(resource => resource.Managed)
            || !string.Equals(VirtualMachineOwnershipPolicy.Fingerprint(definition.Xml), configurationFingerprint, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Storage safety or configuration changed. Request a new preview.");
        }

        VirshDomainXml latest = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
        VirshVirtualMachine latestDomain = await virshClient.GetDomainAsync(name, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (!latestDomain.Persistent || !string.Equals(latestDomain.Uuid, uuid, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(latest.Definition.Uuid, uuid, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(VirtualMachineOwnershipPolicy.Fingerprint(latest.Xml), configurationFingerprint, StringComparison.Ordinal)
            || await virshClient.GetOwnershipAsync(name, cancellationToken) is not (VirtualMachineOwnership.None or VirtualMachineOwnership.ConfigurationOnly))
        {
            throw new InvalidOperationException("The virtual machine changed while full adoption was being prepared.");
        }

        if (VirtualMachineOwnershipPolicy.HasMarker(latest.Xml)
            && VirtualMachineOwnershipPolicy.GetOwnership(latest.Xml) != VirtualMachineOwnership.ConfigurationOnly)
        {
            throw new InvalidOperationException("An ownership marker changed while full adoption was being prepared.");
        }

        (IReadOnlyList<FullAdoptionResource> latestResources, _) = await FullAdoptionSafety.InspectAsync(latest.Definition, options.Value.BaseImageDirectory, virshClient, cancellationToken);
        VirshDomainDefinition? liveDefinition = latestDomain.State == VirshVirtualMachineState.Shutoff
            ? null
            : (await virshClient.DumpXmlAsync(name, inactive: false, cancellationToken)).Definition;
        if (FullAdoptionSafety.Fingerprint(latestResources) != actualFingerprint
            || await virshClient.HasDomainSnapshotsAsync(expectedUuid.ToString(), cancellationToken)
            || (liveDefinition is not null
                && (!string.Equals(liveDefinition.Uuid, uuid, StringComparison.OrdinalIgnoreCase)
                    || !FullAdoptionSafety.StoragePathsMatch(liveDefinition, latestResources))))
        {
            throw new InvalidOperationException("Storage identity, references or live storage changed while adoption was being prepared.");
        }

        FullAdoptionManifest manifest = new(
            expectedUuid.ToString(),
            Guid.NewGuid().ToString(),
            name,
            actualFingerprint,
            resources);
        FullAdoptionManifest persisted = await fullAdoptionStore.PrepareAsync(manifest, cancellationToken);
        if (persisted.Uuid != manifest.Uuid || persisted.Name != manifest.Name || persisted.StorageFingerprint != actualFingerprint
            || FullAdoptionSafety.Fingerprint(persisted.Resources) != actualFingerprint
            || persisted.Status is not ("prepared" or "active"))
        {
            throw new InvalidOperationException("The durable immutable manifest does not match the prepared storage.");
        }

        if (persisted.AdoptionId != manifest.AdoptionId)
        {
            if (persisted.Status != "prepared")
            {
                throw new InvalidOperationException("A different durable adoption already owns this UUID.");
            }

            manifest = persisted;
        }

        await virshClient.SetFullAdoptionMetadataAsync(name, expectedUuid.ToString(), manifest.AdoptionId, actualFingerprint, cancellationToken);
        VirshDomainXml applied = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
        VirshVirtualMachine? refreshed = await virshClient.GetDomainAsync(name, cancellationToken);
        if (refreshed is null || !refreshed.Persistent
            || !string.Equals(refreshed.Uuid, uuid, StringComparison.OrdinalIgnoreCase)
            || VirtualMachineOwnershipPolicy.GetOwnership(applied.Xml) != VirtualMachineOwnership.AdoptedFull
            || !string.Equals(VirtualMachineOwnershipPolicy.Fingerprint(applied.Xml), configurationFingerprint, StringComparison.Ordinal)
            || !string.Equals(VirtualMachineOwnershipPolicy.GetFullAdoptionMarker(applied.Xml).AdoptionId, manifest.AdoptionId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The full adoption marker could not be verified; existing files remain untouched.");
        }

        await fullAdoptionStore.SetStatusAsync(manifest.Uuid, manifest.AdoptionId, "prepared", "active", cancellationToken);
    }

    private async Task<string> GetFullAdoptionSnapshotReasonAsync(string uuid, CancellationToken cancellationToken)
    {
        try
        {
            return await virshClient.HasDomainSnapshotsAsync(uuid, cancellationToken)
                ? "Libvirt domain snapshots prevent full adoption; configuration-only adoption remains available."
                : string.Empty;
        }
        catch (Exception exception) when (exception is InvalidOperationException or VirshCommandException or NotSupportedException)
        {
            return "Libvirt domain snapshots could not be inspected; configuration-only adoption remains available.";
        }
    }

    private async Task<(VirtualMachineAdoptionCandidate Candidate, VirshDomainXml Definition)> InspectAsync(string name, CancellationToken cancellationToken)
    {
        VirshVirtualMachine domain = await virshClient.GetDomainAsync(name, cancellationToken) ?? throw new VirtualMachineNotFoundException(name);
        if (!domain.Persistent)
        {
            throw new InvalidOperationException("Only persistent virtual machines can be adopted.");
        }

        VirshDomainXml definition = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
        if (!Guid.TryParse(domain.Uuid, out Guid uuid) || uuid == Guid.Empty
            || !Guid.TryParse(definition.Definition.Uuid, out Guid definitionUuid) || definitionUuid == Guid.Empty || uuid != definitionUuid)
        {
            throw new InvalidOperationException("The virtual machine UUID could not be verified.");
        }

        string? liveXml = domain.State != VirshVirtualMachineState.Shutoff
            ? (await virshClient.DumpXmlAsync(name, inactive: false, cancellationToken)).Xml
            : null;
        VirtualMachineOwnership ownership = VirtualMachineOwnershipPolicy.Resolve(definition.Xml, liveXml);
        bool hasMarker = VirtualMachineOwnershipPolicy.HasMarker(definition.Xml) || (liveXml is not null && VirtualMachineOwnershipPolicy.HasMarker(liveXml));
        bool recognizedConfigurationOnly = ownership == VirtualMachineOwnership.ConfigurationOnly;
        bool eligible = (!hasMarker && ownership == VirtualMachineOwnership.None) || recognizedConfigurationOnly;
        string reason = eligible ? string.Empty : ownership == VirtualMachineOwnership.AdoptedFull
            ? "This virtual machine already has full ownership."
            : "An existing, unsupported or conflicting ownership marker prevents adoption.";
        return (new VirtualMachineAdoptionCandidate(domain with { ConfigOnly = recognizedConfigurationOnly, FullAdopted = ownership == VirtualMachineOwnership.AdoptedFull }, eligible, reason), definition);
    }

    private void RequireEnabled()
    {
        if (!Enabled)
        {
            throw new InvalidOperationException("Existing virtual machine adoption is disabled on this node.");
        }
    }

    private static void ValidateName(string name)
    {
        if (!VirtualMachineConfigurationPolicy.IsNameValid(name))
        {
            throw new ArgumentException("Virtual machine name is invalid.", nameof(name));
        }
    }
}
