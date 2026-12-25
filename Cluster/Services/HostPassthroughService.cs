using Cluster.Interface;
using Cluster.Models.Options;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record HostPciDeviceInfo(
    string Address,
    string VendorId,
    string DeviceId,
    string PciClass,
    string IommuGroup,
    string Driver,
    bool IsVgpuOrMdev,
    string AssignedVmName);

public sealed record HostUsbDeviceInfo(
    string VendorId,
    string ProductId,
    string BusNum,
    string DevNum,
    string ProductName,
    string AssignedVmName);

public sealed record VmPassthroughState(
    string Name,
    string Uuid,
    IReadOnlyList<string> PciAddresses,
    IReadOnlyList<string> UsbVendorProducts);

// Manages PCI and USB passthrough hostdevs for shutoff natively managed VMs.
// Enforces exclusive device ownership and explicitly excludes vGPU/MDEV devices.
public sealed class HostPassthroughService(
    IOptions<PassthroughOptions> options,
    IOptions<ProvisioningOptions> provisioningOptions,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager)
{
    private static readonly Regex _pciAddressPattern = new("^(?<domain>[0-9a-fA-F]{4}):(?<bus>[0-9a-fA-F]{2}):(?<slot>[0-9a-fA-F]{2})\\.(?<func>[0-7])$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _hex4Pattern = new("^[0-9a-fA-F]{4}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<IReadOnlyList<HostPciDeviceInfo>> ListPciDevicesAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string> assignments = await ScanPciAssignmentsAsync(cancellationToken);
        const string sysPciRoot = "/sys/bus/pci/devices";
        if (!Directory.Exists(sysPciRoot))
        {
            return [];
        }

        List<HostPciDeviceInfo> devices = [];
        foreach (string dir in Directory.EnumerateDirectories(sysPciRoot).OrderBy(item => item, StringComparer.Ordinal))
        {
            string address = Path.GetFileName(dir);
            if (!_pciAddressPattern.IsMatch(address))
            {
                continue;
            }

            string vendor = ReadSysText(Path.Combine(dir, "vendor"));
            string device = ReadSysText(Path.Combine(dir, "device"));
            string pciClass = ReadSysText(Path.Combine(dir, "class"));
            string driver = ReadLinkTargetName(Path.Combine(dir, "driver"));
            string iommu = ReadLinkTargetName(Path.Combine(dir, "iommu_group"));
            bool isMdev = Directory.Exists(Path.Combine(dir, "mdev_supported_types")) || string.Equals(driver, "vfio_mdev", StringComparison.OrdinalIgnoreCase);
            assignments.TryGetValue(address.ToLowerInvariant(), out string? assignedVm);
            devices.Add(new HostPciDeviceInfo(address.ToLowerInvariant(), vendor, device, pciClass, iommu, driver, isMdev, assignedVm ?? string.Empty));
        }

        return devices;
    }

    public async Task<IReadOnlyList<HostUsbDeviceInfo>> ListUsbDevicesAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string> assignments = await ScanUsbAssignmentsAsync(cancellationToken);
        const string sysUsbRoot = "/sys/bus/usb/devices";
        if (!Directory.Exists(sysUsbRoot))
        {
            return [];
        }

        List<HostUsbDeviceInfo> devices = [];
        foreach (string dir in Directory.EnumerateDirectories(sysUsbRoot).OrderBy(item => item, StringComparer.Ordinal))
        {
            string vendor = ReadSysText(Path.Combine(dir, "idVendor")).ToLowerInvariant();
            string product = ReadSysText(Path.Combine(dir, "idProduct")).ToLowerInvariant();
            if (!_hex4Pattern.IsMatch(vendor) || !_hex4Pattern.IsMatch(product))
            {
                continue;
            }

            string busNum = ReadSysText(Path.Combine(dir, "busnum"));
            string devNum = ReadSysText(Path.Combine(dir, "devnum"));
            string productName = ReadSysText(Path.Combine(dir, "product"));
            assignments.TryGetValue($"{vendor}:{product}", out string? assignedVm);
            devices.Add(new HostUsbDeviceInfo(vendor, product, busNum, devNum, productName, assignedVm ?? string.Empty));
        }

        return devices;
    }

    public async Task<VmPassthroughState> GetVmPassthroughAsync(string name, string expectedUuid, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireManagedVmAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                return ReadPassthroughState(vm.Name, vm.Uuid, inactive.Xml);
            },
            cancellationToken);
    }

    public async Task<VmPassthroughState> AttachPciAsync(string name, string expectedUuid, string pciAddress, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        EnsureEnabled();
        string normalized = NormalizePciAddress(pciAddress);
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireShutoffFullVmAsync(name, canonicalUuid, token);
                Dictionary<string, string> assignments = await ScanPciAssignmentsAsync(token);
                if (assignments.TryGetValue(normalized, out string? owner) && !string.Equals(owner, vm.Name, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"PCI device '{normalized}' is already assigned to '{owner}'.");
                }

                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string updatedXml = AddPciHostdevXml(inactive.Xml, normalized);
                await DefineDomainXmlAsync(name, updatedXml, token);
                VirshDomainXml verified = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                return ReadPassthroughState(vm.Name, vm.Uuid, verified.Xml);
            },
            cancellationToken);
    }

    public async Task<VmPassthroughState> DetachPciAsync(string name, string expectedUuid, string pciAddress, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        EnsureEnabled();
        string normalized = NormalizePciAddress(pciAddress);
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireShutoffFullVmAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string updatedXml = RemovePciHostdevXml(inactive.Xml, normalized);
                await DefineDomainXmlAsync(name, updatedXml, token);
                VirshDomainXml verified = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                return ReadPassthroughState(vm.Name, vm.Uuid, verified.Xml);
            },
            cancellationToken);
    }

    public async Task<VmPassthroughState> AttachUsbAsync(string name, string expectedUuid, string vendorId, string productId, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        EnsureEnabled();
        string vendor = NormalizeHex4(vendorId, nameof(vendorId));
        string product = NormalizeHex4(productId, nameof(productId));
        string key = $"{vendor}:{product}";
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireShutoffFullVmAsync(name, canonicalUuid, token);
                Dictionary<string, string> assignments = await ScanUsbAssignmentsAsync(token);
                if (assignments.TryGetValue(key, out string? owner) && !string.Equals(owner, vm.Name, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"USB device '{key}' is already assigned to '{owner}'.");
                }

                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string updatedXml = AddUsbHostdevXml(inactive.Xml, vendor, product);
                await DefineDomainXmlAsync(name, updatedXml, token);
                VirshDomainXml verified = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                return ReadPassthroughState(vm.Name, vm.Uuid, verified.Xml);
            },
            cancellationToken);
    }

    public async Task<VmPassthroughState> DetachUsbAsync(string name, string expectedUuid, string vendorId, string productId, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        EnsureEnabled();
        string vendor = NormalizeHex4(vendorId, nameof(vendorId));
        string product = NormalizeHex4(productId, nameof(productId));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireShutoffFullVmAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string updatedXml = RemoveUsbHostdevXml(inactive.Xml, vendor, product);
                await DefineDomainXmlAsync(name, updatedXml, token);
                VirshDomainXml verified = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                return ReadPassthroughState(vm.Name, vm.Uuid, verified.Xml);
            },
            cancellationToken);
    }

    public static int CountHostdevs(string xml)
    {
        XDocument doc = LoadSecureXml(xml);
        return doc.Root?.Element("devices")?.Elements("hostdev").Count() ?? 0;
    }

    internal static VmPassthroughState ReadPassthroughState(string name, string uuid, string xml)
    {
        XDocument doc = LoadSecureXml(xml);
        List<string> pci = [];
        List<string> usb = [];
        foreach (XElement hostdev in doc.Root?.Element("devices")?.Elements("hostdev") ?? [])
        {
            string? type = hostdev.Attribute("type")?.Value;
            XElement? source = hostdev.Element("source");
            if (string.Equals(type, "pci", StringComparison.Ordinal))
            {
                XElement? address = source?.Element("address");
                if (address is not null)
                {
                    pci.Add(FormatPciAddress(address));
                }
            }
            else if (string.Equals(type, "usb", StringComparison.Ordinal))
            {
                string? vendor = source?.Element("vendor")?.Attribute("id")?.Value;
                string? product = source?.Element("product")?.Attribute("id")?.Value;
                if (!string.IsNullOrEmpty(vendor) && !string.IsNullOrEmpty(product))
                {
                    usb.Add($"{StripHexPrefix(vendor)}:{StripHexPrefix(product)}".ToLowerInvariant());
                }
            }
        }

        return new VmPassthroughState(name, uuid, pci, usb);
    }

    internal static string AddPciHostdevXml(string xml, string normalizedPci)
    {
        Match match = _pciAddressPattern.Match(normalizedPci);
        XDocument doc = LoadSecureXml(xml);
        XElement root = doc.Root ?? throw new InvalidOperationException("Domain XML is missing root element.");
        XElement devices = root.Element("devices") ?? AddChild(root, "devices");
        if (ReadPassthroughState(string.Empty, string.Empty, xml).PciAddresses.Contains(normalizedPci, StringComparer.OrdinalIgnoreCase))
        {
            return doc.ToString(SaveOptions.DisableFormatting);
        }

        XElement hostdev = new(
            "hostdev",
            new XAttribute("mode", "subsystem"),
            new XAttribute("type", "pci"),
            new XAttribute("managed", "yes"),
            new XElement(
                "source",
                new XElement(
                    "address",
                    new XAttribute("domain", $"0x{match.Groups["domain"].Value}"),
                    new XAttribute("bus", $"0x{match.Groups["bus"].Value}"),
                    new XAttribute("slot", $"0x{match.Groups["slot"].Value}"),
                    new XAttribute("function", $"0x{match.Groups["func"].Value}"))));
        devices.Add(hostdev);
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    internal static string RemovePciHostdevXml(string xml, string normalizedPci)
    {
        XDocument doc = LoadSecureXml(xml);
        XElement? match = (doc.Root?.Element("devices")?.Elements("hostdev") ?? []).FirstOrDefault(element =>
            string.Equals(element.Attribute("type")?.Value, "pci", StringComparison.Ordinal)
            && element.Element("source")?.Element("address") is { } addr
            && string.Equals(FormatPciAddress(addr), normalizedPci, StringComparison.OrdinalIgnoreCase));
        match?.Remove();
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    internal static string AddUsbHostdevXml(string xml, string vendor, string product)
    {
        XDocument doc = LoadSecureXml(xml);
        XElement root = doc.Root ?? throw new InvalidOperationException("Domain XML is missing root element.");
        XElement devices = root.Element("devices") ?? AddChild(root, "devices");
        if (ReadPassthroughState(string.Empty, string.Empty, xml).UsbVendorProducts.Contains($"{vendor}:{product}", StringComparer.OrdinalIgnoreCase))
        {
            return doc.ToString(SaveOptions.DisableFormatting);
        }

        XElement hostdev = new(
            "hostdev",
            new XAttribute("mode", "subsystem"),
            new XAttribute("type", "usb"),
            new XAttribute("managed", "yes"),
            new XElement(
                "source",
                new XElement("vendor", new XAttribute("id", $"0x{vendor}")),
                new XElement("product", new XAttribute("id", $"0x{product}"))));
        devices.Add(hostdev);
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    internal static string RemoveUsbHostdevXml(string xml, string vendor, string product)
    {
        XDocument doc = LoadSecureXml(xml);
        XElement? match = (doc.Root?.Element("devices")?.Elements("hostdev") ?? []).FirstOrDefault(element =>
            string.Equals(element.Attribute("type")?.Value, "usb", StringComparison.Ordinal)
            && string.Equals(StripHexPrefix(element.Element("source")?.Element("vendor")?.Attribute("id")?.Value ?? string.Empty), vendor, StringComparison.OrdinalIgnoreCase)
            && string.Equals(StripHexPrefix(element.Element("source")?.Element("product")?.Attribute("id")?.Value ?? string.Empty), product, StringComparison.OrdinalIgnoreCase));
        match?.Remove();
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    private async Task<Dictionary<string, string>> ScanPciAssignmentsAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> domains = await virshClient.ListDomainNamesAsync(cancellationToken);
        foreach (string domain in domains)
        {
            try
            {
                VirshDomainXml xml = await virshClient.DumpXmlAsync(domain, inactive: true, cancellationToken);
                VmPassthroughState state = ReadPassthroughState(domain, string.Empty, xml.Xml);
                foreach (string addr in state.PciAddresses)
                {
                    map[addr] = domain;
                }
            }
            catch
            {
                // Skip inaccessible domains.
            }
        }

        return map;
    }

    private async Task<Dictionary<string, string>> ScanUsbAssignmentsAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> domains = await virshClient.ListDomainNamesAsync(cancellationToken);
        foreach (string domain in domains)
        {
            try
            {
                VirshDomainXml xml = await virshClient.DumpXmlAsync(domain, inactive: true, cancellationToken);
                VmPassthroughState state = ReadPassthroughState(domain, string.Empty, xml.Xml);
                foreach (string usb in state.UsbVendorProducts)
                {
                    map[usb] = domain;
                }
            }
            catch
            {
                // Skip inaccessible domains.
            }
        }

        return map;
    }

    private void EnsureEnabled()
    {
        if (!options.Value.Enabled)
        {
            throw new InvalidOperationException("Hardware passthrough is disabled on this node.");
        }
    }

    private static string NormalizePciAddress(string address)
    {
        string trimmed = (address ?? string.Empty).Trim().ToLowerInvariant();
        if (!_pciAddressPattern.IsMatch(trimmed))
        {
            throw new ArgumentException("PCI address must match DDDD:BB:SS.F.", nameof(address));
        }

        return trimmed;
    }

    private static string NormalizeHex4(string value, string paramName)
    {
        string stripped = StripHexPrefix((value ?? string.Empty).Trim()).ToLowerInvariant();
        if (!_hex4Pattern.IsMatch(stripped))
        {
            throw new ArgumentException("USB ID must be a 4-digit hexadecimal string.", paramName);
        }

        return stripped;
    }

    private static string StripHexPrefix(string value)
    {
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
    }

    private static string FormatPciAddress(XElement address)
    {
        string domain = StripHexPrefix(address.Attribute("domain")?.Value ?? "0").PadLeft(4, '0');
        string bus = StripHexPrefix(address.Attribute("bus")?.Value ?? "0").PadLeft(2, '0');
        string slot = StripHexPrefix(address.Attribute("slot")?.Value ?? "0").PadLeft(2, '0');
        string func = StripHexPrefix(address.Attribute("function")?.Value ?? "0");
        return $"{domain}:{bus}:{slot}.{func}".ToLowerInvariant();
    }

    private async Task<VirshVirtualMachine> RequireManagedVmAsync(string name, string canonicalUuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine vm = await virshClient.GetVirtualMachineAsync(name, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (!string.Equals(vm.Uuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The virtual machine UUID does not match.");
        }

        return vm;
    }

    private async Task<VirshVirtualMachine> RequireShutoffFullVmAsync(string name, string canonicalUuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine vm = await RequireManagedVmAsync(name, canonicalUuid, cancellationToken);
        VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(canonicalUuid, cancellationToken);
        if (ownership != VirtualMachineOwnership.Full)
        {
            throw new InvalidOperationException("Only natively managed virtual machines support passthrough.");
        }

        if (vm.State != VirshVirtualMachineState.Shutoff)
        {
            throw new InvalidOperationException("Virtual machine must be shut off before modifying passthrough devices.");
        }

        return vm;
    }

    private async Task DefineDomainXmlAsync(string name, string xml, CancellationToken cancellationToken)
    {
        string vmBase = Path.GetFullPath(provisioningOptions.Value.VirtualMachineDirectory);
        string vmDir = Path.GetFullPath(Path.Combine(vmBase, name));
        string staging = Path.Combine(vmDir, $".passthrough-update-{Guid.NewGuid():N}.xml");
        await File.WriteAllTextAsync(staging, xml, new UTF8Encoding(false), cancellationToken);
        try
        {
            await virshClient.DefineAsync(staging, cancellationToken);
        }
        finally
        {
            if (File.Exists(staging))
            {
                File.Delete(staging);
            }
        }
    }

    private static string ReadSysText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadLinkTargetName(string path)
    {
        try
        {
            FileSystemInfo? target = Directory.Exists(path) ? new DirectoryInfo(path).ResolveLinkTarget(false) : null;
            return target?.Name ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static XDocument LoadSecureXml(string xml)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        using StringReader reader = new(xml);
        using XmlReader xmlReader = XmlReader.Create(reader, settings);
        return XDocument.Load(xmlReader);
    }

    private static XElement AddChild(XElement parent, string name)
    {
        XElement child = new(name);
        parent.Add(child);
        return child;
    }
}
