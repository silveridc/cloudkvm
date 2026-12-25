using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Cluster.Services;

// Edits only the selected interface bandwidth and disk iotune base values.
public static class VmResourceLimitXml
{
    public const ulong MaximumMbps = 1_000_000;
    public const ulong MaximumBytesPerSecond = 1_125_899_906_842_624;
    public const ulong MaximumIops = 1_000_000_000;
    private static readonly string[] _diskFields = [
        "total_bytes_sec", "read_bytes_sec", "write_bytes_sec",
        "total_iops_sec", "read_iops_sec", "write_iops_sec"];

    public static void Validate(VmResourceLimitUpdate update)
    {
        if (update.Revision is not { Length: 64 } || !update.Revision.All(Uri.IsHexDigit)
            || (!update.HasNetworkChange && !update.HasDiskChange)
            || (update.HasNetworkChange != (update.InterfaceMac is not null))
            || (update.HasDiskChange != (update.DiskTarget is not null)))
        {
            throw new ArgumentException("A revision, at least one limit and exact matching device selectors are required.");
        }

        if (update.InterfaceMac is not null && !IsMac(update.InterfaceMac))
        {
            throw new ArgumentException("A unicast interface MAC is required.");
        }

        if (update.DiskTarget is not null && !Regex.IsMatch(update.DiskTarget, "\\A[a-z][a-z0-9]{0,31}\\z", RegexOptions.CultureInvariant))
        {
            throw new ArgumentException("A disk target is required.");
        }

        if (update.InboundMbps > MaximumMbps || update.OutboundMbps > MaximumMbps
            || update.TotalBytesPerSecond > MaximumBytesPerSecond || update.ReadBytesPerSecond > MaximumBytesPerSecond || update.WriteBytesPerSecond > MaximumBytesPerSecond
            || update.TotalIops > MaximumIops || update.ReadIops > MaximumIops || update.WriteIops > MaximumIops)
        {
            throw new ArgumentOutOfRangeException(nameof(update), "A resource limit exceeds the supported maximum.");
        }
    }

    public static bool IsMac(string value)
    {
        return Regex.IsMatch(value, "\\A[0-9a-fA-F]{2}(:[0-9a-fA-F]{2}){5}\\z", RegexOptions.CultureInvariant)
            && (byte.Parse(value.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) & 1) == 0
            && value != "00:00:00:00:00:00";
    }

    public static ulong ToKiBPerSecond(ulong mbps)
    {
        if (mbps > MaximumMbps)
        {
            throw new ArgumentOutOfRangeException(nameof(mbps));
        }

        return checked(mbps * 1_000_000 / 8 / 1024);
    }

    public static VmResourceLimitSnapshot Read(string xml)
    {
        XElement root = Parse(xml);
        XElement devices = Single(root, "devices") ?? throw new InvalidOperationException("Domain devices are missing.");
        VmInterfaceResourceLimit[] interfaces = devices.Elements("interface").Select(element =>
            {
                string mac = Single(element, "mac")?.Attribute("address")?.Value.ToLowerInvariant() ?? string.Empty;
                XElement? bandwidth = Single(element, "bandwidth");
                return new VmInterfaceResourceLimit(mac, ReadRate(bandwidth, "inbound").Average, ReadRate(bandwidth, "outbound").Average);
            }).ToArray();
        VmDiskResourceLimit[] disks = devices.Elements("disk").Where(element => element.Attribute("device")?.Value is null or "disk").Select(ReadDisk).ToArray();
        return new VmResourceLimitSnapshot(
            Single(root, "name")?.Value ?? string.Empty,
            Single(root, "uuid")?.Value ?? string.Empty,
            VirtualMachineOwnershipPolicy.Fingerprint(xml),
            interfaces,
            disks,
            VirtualMachineOwnershipPolicy.GetOwnership(xml) == VirtualMachineOwnership.ConfigurationOnly);
    }

    public static string Mutate(string xml, VmResourceLimitUpdate update)
    {
        Validate(update);
        XElement root = Parse(xml);
        if (update.HasNetworkChange)
        {
            XElement nic = SelectInterface(root, update.InterfaceMac!);
            XElement? bandwidth = Single(nic, "bandwidth");
            if (bandwidth is null)
            {
                bandwidth = new XElement("bandwidth");
                nic.Add(bandwidth);
            }

            SetRate(bandwidth, "inbound", update.InboundMbps);
            SetRate(bandwidth, "outbound", update.OutboundMbps);
            RemoveEmpty(bandwidth);
        }

        if (update.HasDiskChange)
        {
            XElement disk = SelectDisk(root, update.DiskTarget!);
            XElement? tune = Single(disk, "iotune");

            // An unexposed burst, size_iops_sec or shared group cannot be safely rewritten live.
            if (tune is not null && (tune.HasAttributes || tune.Elements().Any(element => !_diskFields.Contains(element.Name.LocalName, StringComparer.Ordinal))))
            {
                throw new InvalidOperationException("Existing advanced disk tuning must be retained unchanged.");
            }

            if (tune is null)
            {
                tune = new XElement("iotune");
                disk.Add(tune);
            }

            ulong?[] values = [update.TotalBytesPerSecond, update.ReadBytesPerSecond, update.WriteBytesPerSecond, update.TotalIops, update.ReadIops, update.WriteIops];
            for (int index = 0; index < _diskFields.Length; index++)
            {
                XElement? existing = Single(tune, _diskFields[index]);
                if (values[index] is not { } value)
                {
                    continue;
                }

                if (existing is not null && (existing.HasAttributes || existing.HasElements))
                {
                    throw new InvalidOperationException("Unsupported disk limit XML must be retained unchanged.");
                }

                if (value == 0)
                {
                    existing?.Remove();
                }
                else
                {
                    tune.SetElementValue(_diskFields[index], value.ToString(CultureInfo.InvariantCulture));
                }
            }

            VmDiskResourceLimit resulting = ReadDisk(disk);
            if ((resulting.TotalBytesPerSecond > 0 && (resulting.ReadBytesPerSecond > 0 || resulting.WriteBytesPerSecond > 0))
                || (resulting.TotalIops > 0 && (resulting.ReadIops > 0 || resulting.WriteIops > 0)))
            {
                throw new ArgumentException("Total and directional limits in the same dimension are mutually exclusive.");
            }

            RemoveEmpty(tune);
        }

        return root.ToString(SaveOptions.DisableFormatting);
    }

    public static VmResourceLimitNetworkRate ReadRate(string xml, string mac, string direction)
    {
        return ReadRate(Single(SelectInterface(Parse(xml), mac), "bandwidth"), direction);
    }

    public static void RequireSameDevices(string persistentXml, string liveXml, VmResourceLimitUpdate update)
    {
        XElement persistent = Parse(persistentXml);
        XElement live = Parse(liveXml);
        if (update.HasNetworkChange)
        {
            RequireSameDevice(SelectInterface(persistent, update.InterfaceMac!), SelectInterface(live, update.InterfaceMac!), "bandwidth");
        }

        if (update.HasDiskChange)
        {
            RequireSameDevice(SelectDisk(persistent, update.DiskTarget!), SelectDisk(live, update.DiskTarget!), "iotune");
        }
    }

    public static bool RequestedValuesMatch(string expectedXml, string actualXml, VmResourceLimitUpdate update)
    {
        VmResourceLimitSnapshot expected = Read(expectedXml);
        VmResourceLimitSnapshot actual = Read(actualXml);
        if (update.HasNetworkChange)
        {
            VmInterfaceResourceLimit first = expected.Interfaces.Single(item => item.InterfaceMac.Equals(update.InterfaceMac, StringComparison.OrdinalIgnoreCase));
            VmInterfaceResourceLimit second = actual.Interfaces.Single(item => item.InterfaceMac.Equals(update.InterfaceMac, StringComparison.OrdinalIgnoreCase));
            if (first != second
                || ReadRate(expectedXml, update.InterfaceMac!, "inbound") != ReadRate(actualXml, update.InterfaceMac!, "inbound")
                || ReadRate(expectedXml, update.InterfaceMac!, "outbound") != ReadRate(actualXml, update.InterfaceMac!, "outbound"))
            {
                return false;
            }
        }

        return !update.HasDiskChange || expected.Disks.Single(item => item.DiskTarget == update.DiskTarget) == actual.Disks.Single(item => item.DiskTarget == update.DiskTarget);
    }

    private static XElement Parse(string xml)
    {
        XElement root = XElement.Parse(xml, LoadOptions.None);
        if (root.Name != "domain")
        {
            throw new InvalidOperationException("Invalid domain XML.");
        }

        return root;
    }

    private static XElement? Single(XElement parent, string name)
    {
        return parent.Elements(name).SingleOrDefault();
    }

    private static XElement SelectInterface(XElement root, string mac)
    {
        XElement[] matches = root.Elements("devices").Elements("interface").Where(element =>
            string.Equals(Single(element, "mac")?.Attribute("address")?.Value, mac, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || matches[0].Attribute("type")?.Value is not ("bridge" or "network"))
        {
            throw new InvalidOperationException("Exactly one supported interface must match the requested MAC.");
        }

        return matches[0];
    }

    private static XElement SelectDisk(XElement root, string target)
    {
        XElement[] matches = root.Elements("devices").Elements("disk").Where(element => Single(element, "target")?.Attribute("dev")?.Value == target).ToArray();
        if (matches.Length != 1 || matches[0].Attribute("device")?.Value is not (null or "disk")
            || matches[0].Elements("readonly").Any() || matches[0].Elements("shareable").Any()
            || matches[0].Attribute("type")?.Value != "file" || Single(matches[0], "source")?.Attribute("file") is null)
        {
            throw new InvalidOperationException("Exactly one writable, unshared file disk must match the target.");
        }

        return matches[0];
    }

    private static VmDiskResourceLimit ReadDisk(XElement disk)
    {
        XElement? tune = Single(disk, "iotune");
        ulong[] values = _diskFields.Select(name => Number(tune is null ? null : Single(tune, name)?.Value)).ToArray();
        return new VmDiskResourceLimit(Single(disk, "target")?.Attribute("dev")?.Value ?? string.Empty, values[0], values[1], values[2], values[3], values[4], values[5]);
    }

    private static VmResourceLimitNetworkRate ReadRate(XElement? bandwidth, string direction)
    {
        XElement? rate = bandwidth is null ? null : Single(bandwidth, direction);
        return new VmResourceLimitNetworkRate(Number(rate?.Attribute("average")?.Value), Number(rate?.Attribute("peak")?.Value), Number(rate?.Attribute("burst")?.Value));
    }

    private static ulong Number(string? text)
    {
        if (text is null)
        {
            return 0;
        }

        if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
        {
            throw new InvalidOperationException("An existing resource limit is invalid.");
        }

        return value;
    }

    private static void SetRate(XElement bandwidth, string direction, ulong? mbps)
    {
        if (mbps is not { } value)
        {
            return;
        }

        XElement? element = Single(bandwidth, direction);
        VmResourceLimitNetworkRate old = ReadRate(bandwidth, direction);
        ulong average = ToKiBPerSecond(value);
        if (bandwidth.HasAttributes || (element is not null && (element.Nodes().Any()
            || element.Attributes().Any(attribute => attribute.Name != "average" && attribute.Name != "peak" && attribute.Name != "burst")))
            || (old.Peak > 0 && average > old.Peak) || (average == 0 && (old.Peak > 0 || old.Burst > 0)))
        {
            throw new InvalidOperationException("The existing bandwidth burst, peak or advanced tuning is incompatible with this change.");
        }

        if (average == 0)
        {
            element?.Remove();
        }
        else if (element is null)
        {
            bandwidth.Add(new XElement(direction, new XAttribute("average", average)));
        }
        else
        {
            element.SetAttributeValue("average", average.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void RemoveEmpty(XElement element)
    {
        if (!element.HasAttributes && !element.Nodes().Any())
        {
            element.Remove();
        }
    }

    private static void RequireSameDevice(XElement first, XElement second, string tuning)
    {
        XElement left = new(first);
        XElement right = new(second);
        foreach (string name in new[] { tuning, "alias", "address" })
        {
            left.Elements(name).Remove();
            right.Elements(name).Remove();
        }

        // Runtime tap names are assigned by libvirt and are not an identity selector.
        if (first.Name == "interface")
        {
            left.Elements("target").Remove();
            right.Elements("target").Remove();
        }

        if (!XNode.DeepEquals(left, right))
        {
            throw new InvalidOperationException("The persistent and live device identities differ.");
        }
    }
}
