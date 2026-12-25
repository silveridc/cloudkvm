using System.Globalization;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record RescueModeState(bool Enabled, string IsoPath, string TargetDevice);

// Manages rescue ISO attachment and boot order restoration via urn:kvmcontrol:rescue metadata.
public static class RescueModeXml
{
    public const string Namespace = "urn:kvmcontrol:rescue";
    private static readonly XName _elementName = XName.Get("rescue", Namespace);

    public static RescueModeState Read(string xml, string expectedName, string expectedUuid)
    {
        XElement root = ParseAndVerifyDomain(xml, expectedName, expectedUuid);
        XElement? rescue = root.Element("metadata")?.Element(_elementName);
        if (rescue is null || !string.Equals(rescue.Attribute("enabled")?.Value, "true", StringComparison.OrdinalIgnoreCase))
        {
            return new RescueModeState(false, string.Empty, string.Empty);
        }

        string isoPath = rescue.Attribute("iso")?.Value ?? string.Empty;
        string targetDevice = rescue.Attribute("target")?.Value ?? string.Empty;
        return new RescueModeState(true, isoPath, targetDevice);
    }

    public static string Enter(string xml, string expectedName, string expectedUuid, string isoPath)
    {
        if (string.IsNullOrWhiteSpace(isoPath))
        {
            throw new ArgumentException("Rescue ISO path is required.", nameof(isoPath));
        }

        XDocument document = XDocument.Parse(xml, LoadOptions.None);
        XElement root = VerifyDomain(document.Root, expectedName, expectedUuid);
        XElement metadata = EnsureElement(root, "metadata");
        if (metadata.Element(_elementName) is not null)
        {
            return document.ToString(SaveOptions.DisableFormatting);
        }

        XElement os = root.Element("os") ?? throw new InvalidOperationException("The domain XML does not contain an os element.");
        XElement devices = root.Element("devices") ?? throw new InvalidOperationException("The domain XML does not contain a devices element.");

        string targetDevice = SelectFreeSataTarget(devices);
        bool usesDeviceBoot = devices.Elements("disk").Elements("boot").Any()
            || devices.Elements("interface").Elements("boot").Any();

        XElement rescueMetadata = new(
            _elementName,
            new XAttribute("version", "1"),
            new XAttribute("enabled", "true"),
            new XAttribute("iso", isoPath),
            new XAttribute("target", targetDevice),
            new XAttribute("deviceBoot", usesDeviceBoot ? "true" : "false"));

        if (usesDeviceBoot)
        {
            foreach (XElement device in devices.Elements().Where(element => element.Name.LocalName is "disk" or "interface"))
            {
                XElement? boot = device.Element("boot");
                if (boot is null)
                {
                    continue;
                }

                string? orderValue = boot.Attribute("order")?.Value;
                if (int.TryParse(orderValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int order))
                {
                    string key = device.Element("target")?.Attribute("dev")?.Value
                        ?? device.Element("mac")?.Attribute("address")?.Value
                        ?? string.Empty;
                    if (!string.IsNullOrEmpty(key))
                    {
                        rescueMetadata.Add(new XElement(
                            XName.Get("savedDeviceBoot", Namespace),
                            new XAttribute("kind", device.Name.LocalName),
                            new XAttribute("key", key),
                            new XAttribute("order", order.ToString(CultureInfo.InvariantCulture))));
                    }

                    boot.SetAttributeValue("order", (order + 1).ToString(CultureInfo.InvariantCulture));
                }
            }

            devices.Add(CreateRescueCdrom(isoPath, targetDevice, bootOrder: 1));
        }
        else
        {
            foreach (XElement boot in os.Elements("boot"))
            {
                string? dev = boot.Attribute("dev")?.Value;
                if (!string.IsNullOrEmpty(dev))
                {
                    rescueMetadata.Add(new XElement(XName.Get("savedOsBoot", Namespace), new XAttribute("dev", dev)));
                }
            }

            os.Elements("boot").Remove();
            os.Add(new XElement("boot", new XAttribute("dev", "cdrom")));
            os.Add(new XElement("boot", new XAttribute("dev", "hd")));
            devices.Add(CreateRescueCdrom(isoPath, targetDevice, bootOrder: null));
        }

        metadata.Add(rescueMetadata);
        return document.ToString(SaveOptions.DisableFormatting);
    }

    public static string Exit(string xml, string expectedName, string expectedUuid)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.None);
        XElement root = VerifyDomain(document.Root, expectedName, expectedUuid);
        XElement? metadata = root.Element("metadata");
        XElement? rescue = metadata?.Element(_elementName);
        if (rescue is null)
        {
            return document.ToString(SaveOptions.DisableFormatting);
        }

        string isoPath = rescue.Attribute("iso")?.Value ?? string.Empty;
        string targetDevice = rescue.Attribute("target")?.Value ?? string.Empty;
        bool usesDeviceBoot = string.Equals(rescue.Attribute("deviceBoot")?.Value, "true", StringComparison.OrdinalIgnoreCase);

        XElement? devices = root.Element("devices");
        if (devices is not null)
        {
            foreach (XElement disk in devices.Elements("disk").ToArray())
            {
                if (disk.Attribute("device")?.Value == "cdrom"
                    && disk.Element("target")?.Attribute("dev")?.Value == targetDevice
                    && disk.Element("source")?.Attribute("file")?.Value == isoPath)
                {
                    disk.Remove();
                }
            }

            if (usesDeviceBoot)
            {
                foreach (XElement saved in rescue.Elements(XName.Get("savedDeviceBoot", Namespace)))
                {
                    string kind = saved.Attribute("kind")?.Value ?? string.Empty;
                    string key = saved.Attribute("key")?.Value ?? string.Empty;
                    string order = saved.Attribute("order")?.Value ?? string.Empty;
                    XElement? match = devices.Elements(kind).FirstOrDefault(element =>
                        (kind == "disk" && element.Element("target")?.Attribute("dev")?.Value == key)
                        || (kind == "interface" && string.Equals(element.Element("mac")?.Attribute("address")?.Value, key, StringComparison.OrdinalIgnoreCase)));
                    match?.Element("boot")?.SetAttributeValue("order", order);
                }
            }
        }

        if (!usesDeviceBoot)
        {
            XElement? os = root.Element("os");
            if (os is not null)
            {
                os.Elements("boot").Remove();
                foreach (XElement saved in rescue.Elements(XName.Get("savedOsBoot", Namespace)))
                {
                    string? dev = saved.Attribute("dev")?.Value;
                    if (!string.IsNullOrEmpty(dev))
                    {
                        os.Add(new XElement("boot", new XAttribute("dev", dev)));
                    }
                }
            }
        }

        rescue.Remove();
        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement CreateRescueCdrom(string isoPath, string targetDevice, int? bootOrder)
    {
        XElement disk = new(
            "disk",
            new XAttribute("type", "file"),
            new XAttribute("device", "cdrom"),
            new XElement("driver", new XAttribute("name", "qemu"), new XAttribute("type", "raw")),
            new XElement("source", new XAttribute("file", isoPath)),
            new XElement("target", new XAttribute("dev", targetDevice), new XAttribute("bus", "sata")),
            new XElement("readonly"));
        if (bootOrder is { } order)
        {
            disk.Add(new XElement("boot", new XAttribute("order", order.ToString(CultureInfo.InvariantCulture))));
        }

        return disk;
    }

    private static string SelectFreeSataTarget(XElement devices)
    {
        HashSet<string> used = devices.Elements("disk")
            .Select(disk => disk.Element("target")?.Attribute("dev")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (char letter = 'b'; letter <= 'z'; letter++)
        {
            string candidate = $"sd{letter}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No free SATA target device is available for the rescue ISO.");
    }

    private static XElement EnsureElement(XElement parent, string localName)
    {
        XElement? element = parent.Element(localName);
        if (element is null)
        {
            element = new XElement(localName);
            parent.Add(element);
        }

        return element;
    }

    private static XElement ParseAndVerifyDomain(string xml, string expectedName, string expectedUuid)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.None);
        return VerifyDomain(document.Root, expectedName, expectedUuid);
    }

    private static XElement VerifyDomain(XElement? root, string expectedName, string expectedUuid)
    {
        if (root is null || root.Name.LocalName != "domain")
        {
            throw new InvalidOperationException("The domain XML does not contain a domain element.");
        }

        string actualName = root.Element("name")?.Value.Trim() ?? string.Empty;
        string actualUuid = root.Element("uuid")?.Value.Trim() ?? string.Empty;
        if (actualName != expectedName || !string.Equals(actualUuid, expectedUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The domain XML does not match the expected virtual machine identity.");
        }

        return root;
    }
}
