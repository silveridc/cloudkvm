using Cluster.Images;
using Cluster.Interface;
using Cluster.Persistence;
using DiscUtils.Iso9660;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed class VirtualMachineProvisioner(
    IOptions<Models.Options.ProvisioningOptions> options,
    IVirshClient virshClient,
    IVirtualMachineLockManager virtualMachineLockManager,
    ILogger<VirtualMachineProvisioner> logger,
    IFullAdoptionStore? fullAdoptionStore = null,
    ProvisioningReceiptStore? provisioningReceiptStore = null,
    ImageTransferService? imageTransferService = null) : IVirtualMachineProvisioner
{
    private static readonly Regex _namePattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,62}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _macAddressPattern = new("^[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _userNamePattern = new("^[a-z_][a-z0-9_-]{0,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _sshKeyPattern = new("^(ssh-(ed25519|rsa)|ecdsa-sha2-[A-Za-z0-9-]+) [A-Za-z0-9+/=]+(?: [^\\r\\n]*)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _searchDomainPattern = new("^(?=.{1,253}$)(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\\.)*[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private const int _commandTimeoutSeconds = 120;
    internal const string ManagedMarkerFileName = ".managed-by-kvmcontrol";
    internal static readonly SemaphoreSlim ProvisionLock = new(1, 1);

    // Per-VM and global provisioning locks protect creation; rollback matches the domain UUID.
    public async Task<VirshVirtualMachine> CreateAsync(VirtualMachineProvisionRequest request, CancellationToken cancellationToken)
    {
        if (request.Identity is not null)
        {
            throw new InvalidOperationException("Identity-protected creation must use the durable provisioning lifecycle.");
        }

        ValidateRequest(request);
        return await virtualMachineLockManager.RunAsync(
            request.Name,
            _ => CreateWithNameLockHeldAsync(request, cancellationToken),
            cancellationToken);
    }

    // The lifecycle holds the same asynchronous name lock through receipt CAS and host completion.
    internal async Task<VirshVirtualMachine> CreateWithNameLockHeldAsync(VirtualMachineProvisionRequest request, CancellationToken cancellationToken)
    {
        ValidateRequest(request);
        request.Identity?.Validate();
        if (request.Identity is null && provisioningReceiptStore is not null && await provisioningReceiptStore.HasTrackedNameAsync(request.Name, cancellationToken))
        {
            throw new InvalidOperationException("A tracked virtual machine name requires a durable creation identity.");
        }

        await ProvisionLock.WaitAsync(cancellationToken);
        try
        {
            return await CreateLockedAsync(request, cancellationToken);
        }
        finally
        {
            ProvisionLock.Release();
        }
    }

    private async Task<VirshVirtualMachine> CreateLockedAsync(VirtualMachineProvisionRequest request, CancellationToken cancellationToken)
    {
        Models.Options.ProvisioningOptions configuration = options.Value;
        ValidateConfiguredLimits(request, configuration);
        string baseImage = ResolveBaseImage(configuration.BaseImageDirectory, request.BaseImage);
        string virtualMachineDirectory = Path.Combine(Path.GetFullPath(configuration.VirtualMachineDirectory), request.Name);
        string varsPath = Path.Combine(virtualMachineDirectory, "OVMF_VARS.fd");
        string diskPath = Path.Combine(virtualMachineDirectory, "disk.qcow2");
        string cloudInitPath = Path.Combine(virtualMachineDirectory, "cloud-init.iso");
        string domainXmlPath = Path.Combine(virtualMachineDirectory, "domain.xml");
        string domainUuid = request.Identity?.PlannedUuid ?? Guid.NewGuid().ToString("D");

        if (await virshClient.ListVirtualMachinesAsync(cancellationToken) is { Count: var count } && count >= Math.Clamp(configuration.MaximumVirtualMachines, 1, 4096))
        {
            throw new InvalidOperationException("The managed virtual machine limit has been reached.");
        }

        if (await virshClient.DomainExistsAsync(request.Name, cancellationToken)
            || (request.Identity is not null && await virshClient.DomainExistsAsync(domainUuid, cancellationToken)))
        {
            throw new InvalidOperationException($"Virtual machine '{request.Name}' or its planned UUID already exists.");
        }

        if (Directory.Exists(virtualMachineDirectory))
        {
            throw new InvalidOperationException($"Virtual machine storage '{request.Name}' already exists.");
        }

        if (!File.Exists(configuration.OvmfCodePath) || !File.Exists(configuration.OvmfVarsTemplatePath))
        {
            throw new InvalidOperationException("Configured OVMF firmware files are not available.");
        }

        Directory.CreateDirectory(virtualMachineDirectory);
        bool ownsDirectory = true;
        string markerPath = Path.Combine(virtualMachineDirectory, ManagedMarkerFileName);
        bool ownsMarker = false;
        bool definitionAttempted = false;
        try
        {
            SetDirectoryPermissions(virtualMachineDirectory);
            await using (FileStream marker = new(markerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (StreamWriter writer = new(marker, new UTF8Encoding(false)))
            {
                await writer.WriteAsync(domainUuid);
            }

            ownsMarker = true;
            SetFilePermissions(markerPath);
            if (request.Identity is { } identity)
            {
                string creationMarkerPath = Path.Combine(virtualMachineDirectory, ".creation-by-kvmcontrol");
                await File.WriteAllTextAsync(creationMarkerPath, $"{identity.CreationId}\n{identity.PlannedUuid}\n{identity.ExpectedAgentId}\n{identity.RequestFingerprint}\n", cancellationToken);
                SetFilePermissions(creationMarkerPath);
            }

            File.Copy(configuration.OvmfVarsTemplatePath, varsPath);
            SetFilePermissions(varsPath);
            if (request.Identity is { } imageIdentity)
            {
                if (imageTransferService is null)
                {
                    throw new InvalidOperationException("Verified image replica storage is unavailable.");
                }

                // Verify after both provisioning locks and immediately before the backing file is used.
                await imageTransferService.VerifyReplicaAsync(imageIdentity.ImageVersionId, imageIdentity.ExpectedAgentId, imageIdentity.ImageSha256, request.BaseImage, cancellationToken);
            }

            await RunAsync("qemu-img", ["create", "-f", "qcow2", "-b", baseImage, "-F", "qcow2", diskPath], cancellationToken);
            SetFilePermissions(diskPath);
            CreateCloudInitImage(cloudInitPath, request);
            SetFilePermissions(cloudInitPath);
            bool openVSwitchBridge = configuration.OpenVSwitchBridges.Contains(request.BridgeName, StringComparer.OrdinalIgnoreCase);
            string domainXml = CreateDomainXmlForBridge(request, domainUuid, configuration.OvmfCodePath, varsPath, diskPath, cloudInitPath, openVSwitchBridge);
            await File.WriteAllTextAsync(domainXmlPath, domainXml, new UTF8Encoding(false), cancellationToken);
            SetFilePermissions(domainXmlPath);
            definitionAttempted = true;
            await virshClient.DefineAsync(domainXmlPath, cancellationToken);

            if (request.Start)
            {
                await virshClient.ChangePowerStateAsync(request.Name, VirshPowerAction.Start, cancellationToken);
            }

            return await virshClient.GetVirtualMachineAsync(request.Name, cancellationToken)
                ?? throw new InvalidOperationException("Virtual machine was not found after definition.");
        }
        catch (Exception exception)
        {
            // Rollback has its own deadline even if the request was cancelled.
            using CancellationTokenSource cleanupTimeout = new(TimeSpan.FromSeconds(_commandTimeoutSeconds));
            bool domainRemoved = false;
            try
            {
                if (definitionAttempted && await virshClient.DomainExistsAsync(domainUuid, cleanupTimeout.Token))
                {
                    VmOperationsPolicy.RequireDeletionAllowed((await virshClient.DumpXmlAsync(domainUuid, inactive: true, cleanupTimeout.Token)).Xml, request.Name, domainUuid);
                }

                domainRemoved = !definitionAttempted || await virshClient.UndefineIfUuidMatchesAsync(request.Name, domainUuid, cleanupTimeout.Token);
                domainRemoved = domainRemoved
                    && !await virshClient.DomainExistsAsync(request.Name, cleanupTimeout.Token)
                    && await virshClient.GetDomainAsync(request.Name, cleanupTimeout.Token) is null
                    && !await virshClient.DomainExistsAsync(domainUuid, cleanupTimeout.Token)
                    && await virshClient.GetDomainAsync(domainUuid, cleanupTimeout.Token) is null;
            }
            catch (Exception cleanupException)
            {
                logger.LogError(cleanupException, "Unable to remove failed virtual machine definition {VirtualMachineName} ({VirtualMachineUuid}).", request.Name, domainUuid);
            }

            // Keep storage unless the failed domain is confirmed removed and the marker still belongs to it.
            if (domainRemoved && ownsDirectory && Directory.Exists(virtualMachineDirectory)
                && ((!ownsMarker && !File.Exists(markerPath))
                    || (File.Exists(markerPath) && string.Equals(File.ReadAllText(markerPath).Trim(), domainUuid, StringComparison.OrdinalIgnoreCase))))
            {
                try
                {
                    Directory.Delete(virtualMachineDirectory, true);
                }
                catch (Exception cleanupException)
                {
                    logger.LogError(cleanupException, "Unable to remove failed virtual machine storage {VirtualMachineDirectory}.", virtualMachineDirectory);
                }
            }
            else if (ownsDirectory && !domainRemoved)
            {
                logger.LogWarning("Preserving virtual machine storage {VirtualMachineDirectory} because the failed domain could not be confirmed as undefined.", virtualMachineDirectory);
            }

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();
            throw new UnreachableException();
        }
    }

    // Deletion shares the per-VM lock; storage removal requires a matching ownership marker.
    // Running guests require force before undefine also removes their NVRAM.
    public async Task DeleteAsync(string name, bool force, bool deleteStorage, CancellationToken cancellationToken)
    {
        ValidateName(name);
        await virtualMachineLockManager.RunAsync(name, _ => DeleteWithNameLockHeldAsync(name, null, null, force, deleteStorage, cancellationToken), cancellationToken);
    }

    public async Task DeleteIfUuidMatchesAsync(string name, string expectedUuid, bool force, bool deleteStorage, CancellationToken cancellationToken)
    {
        ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        await virtualMachineLockManager.RunAsync(
            name,
            _ => DeleteWithNameLockHeldAsync(name, Guid.Parse(expectedUuid).ToString("D"), null, force, deleteStorage, cancellationToken),
            cancellationToken);
    }

    internal async Task DeleteWithNameLockHeldAsync(string name, string? expectedUuid, string? creationId, bool force, bool deleteStorage, CancellationToken cancellationToken)
    {
        ValidateName(name);
        bool domainExists = await virshClient.DomainExistsAsync(name, cancellationToken);
        VirshVirtualMachine? rawDomain = await virshClient.GetDomainAsync(name, cancellationToken);
        if (domainExists != (rawDomain is not null))
        {
            throw new InvalidOperationException("The virtual machine identity could not be established before deletion.");
        }

        if (expectedUuid is not null && rawDomain is not null && !string.Equals(rawDomain.Uuid, expectedUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The virtual machine UUID does not match the expected domain.");
        }

        // All native, adopted and receipt/lifecycle paths hold the name lock here. Force never bypasses policy.
        if (rawDomain is not null)
        {
            VirshDomainXml deletionDefinition = await virshClient.DumpXmlAsync(rawDomain.Uuid, inactive: true, cancellationToken);
            VmOperationsPolicy.RequireDeletionAllowed(deletionDefinition.Xml, name, rawDomain.Uuid);
        }

        if (expectedUuid is not null && rawDomain is null
            && (await virshClient.DomainExistsAsync(expectedUuid, cancellationToken) || await virshClient.GetDomainAsync(expectedUuid, cancellationToken) is not null))
        {
            throw new InvalidOperationException("The expected UUID still exists under another name; storage is preserved.");
        }

        if (creationId is null)
        {
            bool tracked = provisioningReceiptStore is not null && await provisioningReceiptStore.HasTrackedNameAsync(name, cancellationToken);
            string directory = Path.Combine(Path.GetFullPath(options.Value.VirtualMachineDirectory), name);
            bool creationMarker = File.Exists(Path.Combine(directory, ".creation-by-kvmcontrol"));
            bool creationMetadata = rawDomain is not null && HasCreationMetadata((await virshClient.DumpXmlAsync(rawDomain.Uuid, inactive: true, cancellationToken)).Xml);
            if (tracked || creationMarker || creationMetadata)
            {
                throw new InvalidOperationException("A tracked creation requires UUID and durable creation receipt protected deletion.");
            }
        }
        else
        {
            ProvisioningReceipt receipt = provisioningReceiptStore is null
                ? throw new InvalidOperationException("The durable provisioning receipt store is unavailable.")
                : await provisioningReceiptStore.GetAsync(creationId, cancellationToken)
                    ?? throw new InvalidOperationException("The tracked creation receipt is unavailable.");
            if (receipt.Name != name || receipt.Uuid != expectedUuid || receipt.State != ProvisioningReceiptState.Deleting)
            {
                throw new InvalidOperationException("The tracked deletion does not match its executing receipt.");
            }

            if (rawDomain is not null)
            {
                RequireCreationMetadata((await virshClient.DumpXmlAsync(rawDomain.Uuid, inactive: true, cancellationToken)).Xml, receipt);
            }

            if (deleteStorage)
            {
                RequireCreationStorageIdentity(name, receipt);
            }
        }

        if (!domainExists && fullAdoptionStore is not null && await fullAdoptionStore.FindByNameAsync(name, cancellationToken) is { } tombstone)
        {
            if (tombstone.Status == "deleted")
            {
                return;
            }

            throw new InvalidOperationException("The adopted domain is absent. Its manifest is retained and storage cleanup requires reconciliation.");
        }

        if (rawDomain is null && deleteStorage && Directory.Exists(Path.Combine(Path.GetFullPath(options.Value.VirtualMachineDirectory), name)))
        {
            throw new InvalidOperationException("The inactive VM policy is unavailable; remaining storage is preserved.");
        }

        if (domainExists && await virshClient.GetOwnershipAsync(name, cancellationToken) == VirtualMachineOwnership.AdoptedFull)
        {
            await DeleteAdoptedAsync(name, expectedUuid ?? rawDomain!.Uuid, force, deleteStorage, cancellationToken);
            return;
        }

        if (domainExists && !await virshClient.IsManagedAsync(name, cancellationToken))
        {
            throw new InvalidOperationException("Virtual machine is not managed by KvmControl.");
        }

        string? managedUuid = expectedUuid;
        if (domainExists)
        {
            VirshVirtualMachine domain = await virshClient.GetVirtualMachineAsync(name, cancellationToken)
                ?? throw new InvalidOperationException("Virtual machine is not managed by KvmControl.");
            VirtualMachineOwnershipPolicy.RequireFull(domain);
            if (!string.Equals(domain.Uuid, rawDomain!.Uuid, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The virtual machine UUID changed during the ownership check.");
            }

            managedUuid = domain.Uuid;
        }

        VirshVirtualMachine? virtualMachine = domainExists
            ? await virshClient.GetVirtualMachineAsync(name, cancellationToken)
            : null;
        if (domainExists && virtualMachine is null)
        {
            throw new InvalidOperationException("The virtual machine managed ownership changed during deletion.");
        }

        if (virtualMachine is not null)
        {
            if (!string.Equals(virtualMachine.Uuid, managedUuid, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The virtual machine UUID changed before deletion.");
            }

            if (virtualMachine.State != VirshVirtualMachineState.Shutoff)
            {
                if (!force)
                {
                    throw new InvalidOperationException("Virtual machine must be shut off before deletion, or force must be enabled.");
                }

                await virshClient.ChangePowerStateAsync(virtualMachine.Uuid, VirshPowerAction.ForceOff, cancellationToken);
            }

            VirshVirtualMachine rechecked = await virshClient.GetDomainAsync(name, cancellationToken)
                ?? throw new InvalidOperationException("The virtual machine disappeared before deletion.");
            if (!string.Equals(rechecked.Uuid, managedUuid, StringComparison.OrdinalIgnoreCase) || rechecked.State != VirshVirtualMachineState.Shutoff)
            {
                throw new InvalidOperationException("The virtual machine identity or state changed before deletion.");
            }

            if (!await virshClient.UndefineIfUuidMatchesAsync(name, managedUuid!, cancellationToken))
            {
                throw new InvalidOperationException("The expected virtual machine could not be undefined safely.");
            }

            if (await virshClient.DomainExistsAsync(name, cancellationToken) || await virshClient.GetDomainAsync(name, cancellationToken) is not null
                || await virshClient.DomainExistsAsync(managedUuid!, cancellationToken) || await virshClient.GetDomainAsync(managedUuid!, cancellationToken) is not null)
            {
                throw new InvalidOperationException("The expected virtual machine absence could not be established after deletion.");
            }
        }

        if (!deleteStorage)
        {
            return;
        }

        DeleteManagedStorage(name, managedUuid);
    }

    private async Task DeleteAdoptedAsync(string name, string? expectedUuid, bool force, bool deleteStorage, CancellationToken cancellationToken)
    {
        if (fullAdoptionStore is null)
        {
            throw new InvalidOperationException("The durable full adoption manifest is unavailable.");
        }

        VirshVirtualMachine domain = await virshClient.GetVirtualMachineAsync(name, cancellationToken)
            ?? throw new InvalidOperationException("The adopted virtual machine ownership could not be verified.");
        if (expectedUuid is not null && !string.Equals(domain.Uuid, expectedUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The adopted virtual machine does not match the expected UUID.");
        }

        VirshDomainXml definition = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
        string? liveXml = domain.State == VirshVirtualMachineState.Shutoff
            ? null
            : (await virshClient.DumpXmlAsync(name, inactive: false, cancellationToken)).Xml;
        FullAdoptionManifest manifest = await FullAdoptionSafety.VerifyAsync(name, domain, definition.Xml, liveXml, fullAdoptionStore, virshClient, options.Value, requireActive: true, cancellationToken);
        if (domain.State != VirshVirtualMachineState.Shutoff && !force)
        {
            throw new InvalidOperationException("Virtual machine must be shut off before deletion, or force must be enabled.");
        }

        if (manifest.Status == "active")
        {
            await fullAdoptionStore.SetStatusAsync(manifest.Uuid, manifest.AdoptionId, "active", "deleting", cancellationToken);
        }

        if (domain.State != VirshVirtualMachineState.Shutoff)
        {
            await virshClient.ChangePowerStateAsync(domain.Uuid, VirshPowerAction.ForceOff, cancellationToken);
        }

        VirshVirtualMachine rechecked = await virshClient.GetDomainAsync(name, cancellationToken)
            ?? throw new InvalidOperationException("The adopted virtual machine disappeared before undefine.");
        if (rechecked.State != VirshVirtualMachineState.Shutoff || !string.Equals(rechecked.Uuid, manifest.Uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The adopted virtual machine changed before undefine.");
        }

        await FullAdoptionSafety.VerifyAsync(name, rechecked, (await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken)).Xml, null, fullAdoptionStore, virshClient, options.Value, requireActive: true, cancellationToken);
        if (!await virshClient.UndefinePreservingNvramIfUuidMatchesAsync(name, manifest.Uuid, cancellationToken))
        {
            throw new InvalidOperationException("The expected adopted virtual machine could not be undefined safely.");
        }

        if (deleteStorage)
        {
            // No directory ownership is inferred. Each exact file is checked again after undefine.
            foreach (FullAdoptionResource resource in manifest.Resources.Where(item => item.Managed))
            {
                if (AdoptionFileIdentity.Read(resource.Path) != resource.Identity
                    || await virshClient.HasExternalDomainReferenceAsync(resource.Path, manifest.Uuid, cancellationToken))
                {
                    throw new InvalidOperationException("Adopted storage changed after undefine; remaining files are preserved.");
                }

                File.Delete(resource.Path);
            }
        }

        await fullAdoptionStore.SetStatusAsync(manifest.Uuid, manifest.AdoptionId, "deleting", "deleted", cancellationToken);
    }

    private void DeleteManagedStorage(string name, string? managedUuid)
    {
        string root = Path.GetFullPath(options.Value.VirtualMachineDirectory);
        string virtualMachineDirectory = Path.GetFullPath(Path.Combine(root, name));
        if (!virtualMachineDirectory.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Virtual machine storage is outside the managed directory.");
        }

        if (Directory.Exists(virtualMachineDirectory))
        {
            DirectoryInfo directoryInfo = new(virtualMachineDirectory);
            if (directoryInfo.LinkTarget is not null || (directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("Symbolic-link virtual machine storage is not allowed.");
            }

            string markerPath = Path.Combine(virtualMachineDirectory, ManagedMarkerFileName);
            if (!File.Exists(markerPath))
            {
                return;
            }

            string marker = File.ReadAllText(markerPath).Trim();
            if (!Guid.TryParse(marker, out _)
                || (managedUuid is not null && !string.Equals(marker, managedUuid, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Virtual machine storage is not managed by KvmControl.");
            }

            Directory.Delete(virtualMachineDirectory, true);
        }
    }

    internal static void CreateCloudInitImage(string path, VirtualMachineProvisionRequest request)
    {
        string userData = CreateUserData(request);
        string networkConfig = CreateNetworkConfig(request);
        if (userData.Length + networkConfig.Length > 3 * 1024 * 1024)
        {
            throw new ArgumentException("Cloud-init data exceeds the maximum seed size.", nameof(request));
        }

        string instanceId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{userData}\n{networkConfig}"))).ToLowerInvariant();

        // NoCloud needs the cidata label and intact file names; Joliet suffices without Rock Ridge.
        UTF8Encoding utf8 = new(false);
        CDBuilder builder = new()
        {
            // Fill the UTF-16 field: DiscUtils otherwise pads its remaining bytes with ASCII spaces.
            VolumeIdentifier = "cidata".PadRight(16),
            UseJoliet = true,
        };
        builder.AddFile("user-data", utf8.GetBytes(userData));
        builder.AddFile("meta-data", utf8.GetBytes($"instance-id: {instanceId}\nlocal-hostname: {request.Name}\n"));
        builder.AddFile("network-config", utf8.GetBytes(networkConfig));
        builder.Build(path);
    }

    private static string CreateUserData(VirtualMachineProvisionRequest request)
    {
        StringBuilder builder = new("#cloud-config\n");
        builder.AppendLine("users:");
        builder.AppendLine("  - default");
        builder.AppendLine($"  - name: {request.CloudInit.UserName}");
        builder.AppendLine("    sudo: ALL=(ALL) NOPASSWD:ALL");
        builder.AppendLine("    shell: /bin/bash");
        builder.AppendLine("    ssh_authorized_keys:");
        foreach (string key in request.CloudInit.SshAuthorizedKeys)
        {
            builder.AppendLine($"      - '{key.Replace("'", "''", StringComparison.Ordinal)}'");
        }

        builder.AppendLine("ssh_pwauth: false");
        builder.AppendLine("disable_root: true");
        return builder.ToString();
    }

    internal static string CreateNetworkConfig(VirtualMachineProvisionRequest request)
    {
        CloudInitConfiguration cloudInit = request.CloudInit;
        StringBuilder builder = new("version: 2\nethernets:\n");
        builder.AppendLine("  eth0:");
        builder.AppendLine($"    match:\n      macaddress: '{request.MacAddress.ToLowerInvariant()}'");
        builder.AppendLine("    set-name: eth0");
        if (string.Equals(cloudInit.Ipv4Address, "dhcp", StringComparison.OrdinalIgnoreCase))
        {
            builder.AppendLine("    dhcp4: true");
        }
        else
        {
            builder.AppendLine("    dhcp4: false");
            builder.AppendLine($"    addresses: ['{cloudInit.Ipv4Address}']");
            if (!string.IsNullOrEmpty(cloudInit.Ipv4Gateway))
            {
                // CentOS 9 cloud-init's sysconfig renderer requires a CIDR for the default route.
                builder.AppendLine($"    routes:\n      - to: 0.0.0.0/0\n        via: {cloudInit.Ipv4Gateway}");
            }
        }

        string[] searchDomains = ParseSearchDomains(cloudInit.SearchDomain);
        if (cloudInit.DnsServers.Count > 0 || searchDomains.Length > 0)
        {
            builder.AppendLine("    nameservers:");
            if (cloudInit.DnsServers.Count > 0)
            {
                builder.AppendLine($"      addresses: [{string.Join(", ", cloudInit.DnsServers)}]");
            }

            if (searchDomains.Length > 0)
            {
                builder.AppendLine($"      search: [{string.Join(", ", searchDomains.Select(domain => $"'{domain}'"))}]");
            }
        }

        return builder.ToString();
    }

    private static string[] ParseSearchDomains(string searchDomain)
    {
        if (searchDomain.Length > 1523)
        {
            throw new ArgumentException("Cloud-init search domains are invalid.", nameof(searchDomain));
        }

        string[] domains = searchDomain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (domains.Length > 6 || domains.Any(domain => domain.Any(char.IsControl) || !_searchDomainPattern.IsMatch(domain)))
        {
            throw new ArgumentException("Cloud-init requires at most six valid DNS search domains.", nameof(searchDomain));
        }

        return domains;
    }

    private static string CreateDomainXml(VirtualMachineProvisionRequest request, string domainUuid, string codePath, string varsPath, string diskPath, string cloudInitPath)
    {
        return CreateDomainXmlForBridge(request, domainUuid, codePath, varsPath, diskPath, cloudInitPath, false);
    }

    private static string CreateDomainXmlForBridge(VirtualMachineProvisionRequest request, string domainUuid, string codePath, string varsPath, string diskPath, string cloudInitPath, bool openVSwitchBridge)
    {
        XmlWriterSettings settings = new() { Indent = true, OmitXmlDeclaration = true };
        StringBuilder output = new();
        using XmlWriter writer = XmlWriter.Create(output, settings);
        writer.WriteStartElement("domain");
        writer.WriteAttributeString("type", "kvm");
        writer.WriteElementString("name", request.Name);
        writer.WriteElementString("uuid", domainUuid);
        writer.WriteStartElement("metadata");
        writer.WriteStartElement("managed", "urn:kvmcontrol:managed");
        writer.WriteAttributeString("version", "1");
        writer.WriteString(domainUuid);
        writer.WriteEndElement();
        if (request.Identity is { } identity)
        {
            writer.WriteStartElement("creation", "urn:kvmcontrol:creation");
            writer.WriteAttributeString("version", "1");
            writer.WriteAttributeString("id", identity.CreationId);
            writer.WriteAttributeString("uuid", identity.PlannedUuid);
            writer.WriteAttributeString("agentId", identity.ExpectedAgentId);
            writer.WriteAttributeString("fingerprint", identity.RequestFingerprint);
            writer.WriteAttributeString("imageVersionId", identity.ImageVersionId);
            writer.WriteAttributeString("imageSha256", identity.ImageSha256);
            writer.WriteAttributeString("ipBindingId", identity.IpBindingId);
            writer.WriteAttributeString("attempt", identity.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteAttributeString("mac", request.MacAddress.ToLowerInvariant());
            writer.WriteAttributeString("bridge", request.BridgeName);
            writer.WriteAttributeString("ipv4", request.CloudInit.Ipv4Address);
            writer.WriteAttributeString("networkSha256", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CreateNetworkConfig(request)))));
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteElementString("memory", (request.MemoryMiB * 1024).ToString());
        writer.WriteElementString("currentMemory", (request.MemoryMiB * 1024).ToString());
        writer.WriteElementString("vcpu", request.VirtualCpuCount.ToString());
        writer.WriteStartElement("os");
        writer.WriteStartElement("type");
        writer.WriteAttributeString("arch", "x86_64");
        writer.WriteAttributeString("machine", "q35");
        writer.WriteString("hvm");
        writer.WriteEndElement();
        writer.WriteStartElement("loader");
        writer.WriteAttributeString("readonly", "yes");
        writer.WriteAttributeString("type", "pflash");
        writer.WriteString(codePath);
        writer.WriteEndElement();
        writer.WriteElementString("nvram", varsPath);
        writer.WriteEndElement();
        writer.WriteStartElement("features");
        writer.WriteElementString("acpi", string.Empty);
        writer.WriteEndElement();
        writer.WriteStartElement("cpu");
        writer.WriteAttributeString("mode", "host-passthrough");
        writer.WriteEndElement();
        writer.WriteStartElement("devices");
        WriteDisk(writer, diskPath, "disk", "virtio", "vda");
        WriteDisk(writer, cloudInitPath, "cdrom", "sata", "sda");
        writer.WriteStartElement("interface");
        writer.WriteAttributeString("type", "bridge");
        writer.WriteStartElement("mac");
        writer.WriteAttributeString("address", request.MacAddress);
        writer.WriteEndElement();
        writer.WriteStartElement("source");
        writer.WriteAttributeString("bridge", request.BridgeName);
        writer.WriteEndElement();
        if (openVSwitchBridge)
        {
            writer.WriteStartElement("virtualport");
            writer.WriteAttributeString("type", "openvswitch");
            writer.WriteEndElement();
        }

        writer.WriteStartElement("model");
        writer.WriteAttributeString("type", "virtio");
        writer.WriteEndElement();
        writer.WriteEndElement();

        // Request fresh guest memory statistics without changing the balloon target.
        writer.WriteStartElement("memballoon");
        writer.WriteAttributeString("model", "virtio");
        writer.WriteStartElement("stats");
        writer.WriteAttributeString("period", "10");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("channel");
        writer.WriteAttributeString("type", "unix");
        writer.WriteStartElement("target");
        writer.WriteAttributeString("type", "virtio");
        writer.WriteAttributeString("name", GuestNetworkReader.ChannelName);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("graphics");
        writer.WriteAttributeString("type", "vnc");
        writer.WriteAttributeString("autoport", "yes");
        writer.WriteAttributeString("listen", "127.0.0.1");
        writer.WriteAttributeString("passwd", Convert.ToBase64String(RandomNumberGenerator.GetBytes(6)));
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.Flush();
        return output.ToString();
    }

    private static void WriteDisk(XmlWriter writer, string path, string device, string bus, string target)
    {
        writer.WriteStartElement("disk");
        writer.WriteAttributeString("type", "file");
        writer.WriteAttributeString("device", device);
        writer.WriteStartElement("driver");
        writer.WriteAttributeString("name", "qemu");
        writer.WriteAttributeString("type", device == "disk" ? "qcow2" : "raw");
        writer.WriteEndElement();
        writer.WriteStartElement("source");
        writer.WriteAttributeString("file", path);
        writer.WriteEndElement();
        writer.WriteStartElement("target");
        writer.WriteAttributeString("dev", target);
        writer.WriteAttributeString("bus", bus);
        writer.WriteEndElement();
        if (device == "cdrom")
        {
            writer.WriteElementString("readonly", string.Empty);
        }

        writer.WriteEndElement();
    }

    internal static string ResolveBaseImage(string baseImageDirectory, string baseImage)
    {
        if (!_namePattern.IsMatch(baseImage) || !baseImage.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Base image must be an approved qcow2 filename.", nameof(baseImage));
        }

        string root = Path.GetFullPath(baseImageDirectory);
        string path = Path.GetFullPath(Path.Combine(root, baseImage));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path))
        {
            throw new ArgumentException("Base image was not found in the approved image directory.", nameof(baseImage));
        }

        EnsureNoSymbolicLinks(root, path);
        return path;
    }

    private static void EnsureNoSymbolicLinks(string root, string path)
    {
        FileSystemInfo current = new DirectoryInfo(root);
        if (current.LinkTarget is not null || (current.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new ArgumentException("Symbolic links are not allowed in the base image path.", nameof(path));
        }

        string relative = Path.GetRelativePath(root, path);
        foreach (string component in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = current is DirectoryInfo directory
                ? (FileSystemInfo)new FileInfo(Path.Combine(directory.FullName, component))
                : throw new ArgumentException("Base image path is invalid.", nameof(path));
            if (current.LinkTarget is not null || (current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArgumentException("Symbolic links are not allowed in the base image path.", nameof(path));
            }
        }
    }

    private static void ValidateConfiguredLimits(VirtualMachineProvisionRequest request, Models.Options.ProvisioningOptions configuration)
    {
        ulong maximumMemoryMiB = Math.Clamp(configuration.MaximumMemoryMiB, 512, 1_048_576);
        uint maximumVirtualCpuCount = Math.Clamp(configuration.MaximumVirtualCpuCount, 1, 256);
        if (request.MemoryMiB > maximumMemoryMiB || request.VirtualCpuCount > maximumVirtualCpuCount)
        {
            throw new ArgumentException("Requested virtual machine resources exceed the configured node limits.", nameof(request));
        }

        if (configuration.AllowedBridges.Length == 0 || !configuration.AllowedBridges.Contains(request.BridgeName, StringComparer.Ordinal))
        {
            throw new ArgumentException("The requested bridge is not approved for virtual machines.", nameof(request));
        }
    }

    private static void SetDirectoryPermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            // QEMU runs unprivileged and needs search access to files libvirt grants to its runtime user.
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherExecute);
        }
    }

    internal static void SetFilePermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    internal static void ValidateName(string name)
    {
        if (name is null || !_namePattern.IsMatch(name))
        {
            throw new ArgumentException("Virtual machine name is invalid.", nameof(name));
        }
    }

    internal bool HasStorageResidue(string name)
    {
        ValidateName(name);
        string path = Path.Combine(Path.GetFullPath(options.Value.VirtualMachineDirectory), name);
        try
        {
            // Exists() suppresses I/O and access errors, which must not become release evidence.
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private void RequireCreationStorageIdentity(string name, ProvisioningReceipt receipt)
    {
        string path = Path.Combine(Path.GetFullPath(options.Value.VirtualMachineDirectory), name);
        if (!HasStorageResidue(name))
        {
            return;
        }

        DirectoryInfo directory = new(path);
        if (!directory.Exists || directory.LinkTarget is not null || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Tracked creation storage is not an ordinary managed directory.");
        }

        FileInfo marker = new(Path.Combine(path, ".creation-by-kvmcontrol"));
        string expected = $"{receipt.CreationId}\n{receipt.Uuid}\n{receipt.AgentId}\n{receipt.Fingerprint}\n";
        if (!marker.Exists || marker.LinkTarget is not null || (marker.Attributes & FileAttributes.ReparsePoint) != 0
            || marker.Length > 1024 || File.ReadAllText(marker.FullName) != expected)
        {
            throw new InvalidOperationException("Tracked creation storage identity does not match its durable receipt.");
        }
    }

    internal static bool HasCreationMetadata(string xml)
    {
        return XDocument.Parse(xml).Root?.Element("metadata")?.Elements().Any(element => element.Name.NamespaceName == "urn:kvmcontrol:creation") == true;
    }

    internal (string Mac, string Bridge, string Address) ReadCreationNetworkEvidence(string xml, ProvisioningReceipt receipt)
    {
        RequireCreationMetadata(xml, receipt);
        RequireCreationStorageIdentity(receipt.Name, receipt);
        XElement root = XDocument.Parse(xml).Root ?? throw new InvalidOperationException("The created domain XML is missing.");
        XElement marker = root.Element("metadata")!.Elements(XName.Get("creation", "urn:kvmcontrol:creation")).Single();
        string mac = marker.Attribute("mac")?.Value ?? string.Empty;
        string bridge = marker.Attribute("bridge")?.Value ?? string.Empty;
        string address = marker.Attribute("ipv4")?.Value ?? string.Empty;
        string digest = marker.Attribute("networkSha256")?.Value ?? string.Empty;
        XElement[] interfaces = root.Element("devices")?.Elements("interface").ToArray() ?? [];
        if (!_macAddressPattern.IsMatch(mac) || !_namePattern.IsMatch(bridge) || interfaces.Length != 1
            || interfaces[0].Attribute("type")?.Value != "bridge"
            || !string.Equals(interfaces[0].Element("mac")?.Attribute("address")?.Value, mac, StringComparison.OrdinalIgnoreCase)
            || interfaces[0].Element("source")?.Attribute("bridge")?.Value != bridge
            || digest.Length != 64 || !digest.All(char.IsAsciiHexDigit))
        {
            throw new InvalidOperationException("The actual NIC does not match the protected creation network identity.");
        }

        string seed = Path.Combine(Path.GetFullPath(options.Value.VirtualMachineDirectory), receipt.Name, "cloud-init.iso");
        XElement[] attached = root.Element("devices")?.Elements("disk")
            .Where(disk => disk.Attribute("device")?.Value == "cdrom" && disk.Attribute("type")?.Value == "file"
                && disk.Element("source")?.Attribute("file")?.Value == seed).ToArray() ?? [];
        if (attached.Length != 1)
        {
            throw new InvalidOperationException("The protected Cloud-init seed is not uniquely attached.");
        }

        string seedIdentity = AdoptionFileIdentity.Read(seed);
        FileInfo seedFile = new(seed);
        if (seedFile.Length is < 32768 or > 8388608)
        {
            throw new InvalidOperationException("The attached Cloud-init seed is outside its size bounds.");
        }

        using FileStream stream = new(seed, FileMode.Open, FileAccess.Read, FileShare.Read);
        using CDReader filesystem = new(stream, true);

        // CDBuilder appends an empty extension and ISO version to extensionless Joliet names.
        using Stream network = filesystem.OpenFile("network-config.;1", FileMode.Open);
        if (network.Length > 3 * 1024 * 1024)
        {
            throw new InvalidOperationException("The attached Cloud-init network configuration is too large.");
        }

        using MemoryStream bytes = new();
        network.CopyTo(bytes);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray())) != digest.ToLowerInvariant()
            || seedIdentity != AdoptionFileIdentity.Read(seed))
        {
            throw new InvalidOperationException("The attached Cloud-init network configuration identity changed.");
        }

        string actualAddress = address.Equals("dhcp", StringComparison.OrdinalIgnoreCase) ? "dhcp" : address.Split('/')[0];
        if (actualAddress != "dhcp" && (!IPAddress.TryParse(actualAddress, out IPAddress? parsed)
            || parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
        {
            throw new InvalidOperationException("The protected creation address is not IPv4 or DHCP.");
        }

        return (mac.ToLowerInvariant(), bridge, actualAddress);
    }

    internal static void RequireCreationMetadata(string xml, ProvisioningReceipt receipt)
    {
        XElement? root = XDocument.Parse(xml).Root;
        XElement[] markers = root?.Element("metadata")?.Elements(XName.Get("creation", "urn:kvmcontrol:creation")).ToArray() ?? [];
        if (root?.Element("uuid")?.Value.Trim() != receipt.Uuid || markers.Length != 1
            || markers[0].Attribute("id")?.Value != receipt.CreationId
            || markers[0].Attribute("uuid")?.Value != receipt.Uuid
            || markers[0].Attribute("agentId")?.Value != receipt.AgentId
            || markers[0].Attribute("fingerprint")?.Value != receipt.Fingerprint
            || markers[0].Attribute("imageVersionId")?.Value != receipt.ImageVersionId
            || markers[0].Attribute("imageSha256")?.Value != receipt.ImageSha256
            || markers[0].Attribute("ipBindingId")?.Value != receipt.IpBindingId
            || markers[0].Attribute("attempt")?.Value != receipt.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            throw new InvalidOperationException("The domain creation metadata does not match the durable receipt.");
        }
    }

    internal static void ValidateRequest(VirtualMachineProvisionRequest request)
    {
        if (!_namePattern.IsMatch(request.Name))
        {
            throw new ArgumentException("Virtual machine name is invalid.", nameof(request));
        }

        if (request.MemoryMiB is < 512 or > 1_048_576 || request.VirtualCpuCount is 0 or > 256)
        {
            throw new ArgumentException("Memory must be 512-1048576 MiB and virtual CPU count must be 1-256.", nameof(request));
        }

        if (!_namePattern.IsMatch(request.BridgeName) || !_macAddressPattern.IsMatch(request.MacAddress))
        {
            throw new ArgumentException("Bridge name or MAC address is invalid.", nameof(request));
        }

        if (request.CloudInit.DnsServers.Count > 8 || !_userNamePattern.IsMatch(request.CloudInit.UserName) || request.CloudInit.SshAuthorizedKeys.Count is 0 or > 32 || request.CloudInit.SshAuthorizedKeys.Any(key => key.Length > 8192 || !_sshKeyPattern.IsMatch(key)))
        {
            throw new ArgumentException("Cloud-init user or SSH public keys are invalid.", nameof(request));
        }

        if (!string.Equals(request.CloudInit.Ipv4Address, "dhcp", StringComparison.OrdinalIgnoreCase))
        {
            string[] addressParts = request.CloudInit.Ipv4Address.Split('/', 2);
            if (addressParts.Length != 2 || !IPAddress.TryParse(addressParts[0], out IPAddress? address)
                || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
                || !byte.TryParse(addressParts[1], out byte prefix) || prefix > 32
                || (!string.IsNullOrEmpty(request.CloudInit.Ipv4Gateway)
                    && (!IPAddress.TryParse(request.CloudInit.Ipv4Gateway, out IPAddress? gateway) || gateway.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)))
            {
                throw new ArgumentException("Static IPv4 cloud-init configuration is invalid.", nameof(request));
            }
        }

        if (request.CloudInit.DnsServers.Any(server => !IPAddress.TryParse(server, out IPAddress? parsed) || parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
        {
            throw new ArgumentException("Cloud-init DNS servers must be IPv4 addresses.", nameof(request));
        }

        ParseSearchDomains(request.CloudInit.SearchDomain);
    }

    internal static async Task RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Unable to start {fileName}.");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(_commandTimeoutSeconds));
        using CancellationTokenSource linkedTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        Task<string> output = process.StandardOutput.ReadToEndAsync(linkedTokenSource.Token);
        Task<string> error = process.StandardError.ReadToEndAsync(linkedTokenSource.Token);
        try
        {
            await process.WaitForExitAsync(linkedTokenSource.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                process.WaitForExit();
            }

            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{fileName} exited with code {process.ExitCode}: {(await error).Trim()}");
        }

        await output;
    }
}
