using System.Globalization;
using System.Xml.Linq;

namespace Cluster.Services;

public static class VirshDomainXmlParser
{
    public static VirshDomainDefinition Parse(string xml)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(xml, LoadOptions.None);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("The domain XML could not be parsed.", exception);
        }

        XElement? root = document.Root;
        if (root is null || root.Name.LocalName != "domain")
        {
            throw new InvalidOperationException("The domain XML does not contain a domain element.");
        }

        string uuid = root.Element("uuid")?.Value.Trim()
            ?? throw new InvalidOperationException("The domain XML does not contain a UUID.");
        ulong maximumMemoryKiB = ParseMemory(root.Element("memory"));
        ulong currentMemoryKiB = root.Element("currentMemory") is null ? maximumMemoryKiB : ParseMemory(root.Element("currentMemory"));
        uint virtualCpuCount = uint.TryParse(root.Element("vcpu")?.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint parsedVcpu)
            ? parsedVcpu
            : throw new InvalidOperationException("The domain XML does not contain a valid vCPU count.");

        List<VirshDomainDisk> disks = new();
        foreach (XElement disk in root.Elements("devices").Elements("disk"))
        {
            disks.Add(new VirshDomainDisk(
                disk.Attribute("device")?.Value ?? "disk",
                disk.Element("target")?.Attribute("dev")?.Value ?? string.Empty,
                disk.Element("source")?.Attribute("file")?.Value ?? disk.Element("source")?.Attribute("dev")?.Value,
                disk.Element("driver")?.Attribute("type")?.Value,
                disk.Attribute("type")?.Value ?? "file",
                disk.Element("readonly") is not null));
        }

        XElement? nvram = root.Element("os")?.Element("nvram");
        string? nvramPath = nvram?.Element("source")?.Attribute("file")?.Value ?? (nvram?.HasElements == false ? nvram.Value : null);

        return new VirshDomainDefinition(uuid, maximumMemoryKiB, currentMemoryKiB, virtualCpuCount, disks, string.IsNullOrWhiteSpace(nvramPath) ? null : nvramPath);
    }

    // libvirt defaults to KiB when unit is omitted.
    private static ulong ParseMemory(XElement? element)
    {
        if (element is null || !ulong.TryParse(element.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong value))
        {
            throw new InvalidOperationException("The domain XML does not contain a valid memory amount.");
        }

        return element.Attribute("unit")?.Value.Trim().ToLowerInvariant() switch
        {
            null or "" or "kib" or "k" => value,
            "mib" or "m" => checked(value * 1024),
            "gib" or "g" => checked(value * 1024 * 1024),
            "tib" or "t" => checked(value * 1024 * 1024 * 1024),
            "b" or "bytes" => checked((value + 1023) / 1024),
            _ => throw new InvalidOperationException("The domain XML memory unit is not supported."),
        };
    }
}
