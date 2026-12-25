using System.Xml.Linq;

namespace Cluster.Services;

public sealed record VmTemplateState(bool IsTemplate, string MarkedAtUtc);

// Marks natively managed virtual machines as templates so they cannot be accidentally started.
public static class VmTemplateMetadata
{
    public const string Namespace = "urn:kvmcontrol:template";
    private static readonly XName _elementName = XName.Get("template", Namespace);

    public static VmTemplateState Read(string xml, string expectedUuid)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.None);
        XElement? root = document.Root;
        if (root is null || root.Name.LocalName != "domain")
        {
            throw new InvalidOperationException("The domain XML does not contain a domain element.");
        }

        XElement? element = root.Element("metadata")?.Element(_elementName);
        if (element is null)
        {
            return new VmTemplateState(false, string.Empty);
        }

        string? recordedUuid = element.Attribute("uuid")?.Value;
        if (!string.Equals(recordedUuid, expectedUuid, StringComparison.OrdinalIgnoreCase))
        {
            return new VmTemplateState(false, string.Empty);
        }

        return new VmTemplateState(true, element.Attribute("markedAt")?.Value ?? string.Empty);
    }

    public static string Mark(string xml, string expectedName, string expectedUuid, DateTimeOffset markedAtUtc)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.None);
        XElement root = document.Root ?? throw new InvalidOperationException("The domain XML does not contain a domain element.");
        string actualName = root.Element("name")?.Value.Trim() ?? string.Empty;
        string actualUuid = root.Element("uuid")?.Value.Trim() ?? string.Empty;
        if (actualName != expectedName || !string.Equals(actualUuid, expectedUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The domain XML does not match the expected virtual machine identity.");
        }

        XElement metadata = root.Element("metadata") ?? CreateChild(root, "metadata");
        if (metadata.Element(_elementName) is not null)
        {
            return document.ToString(SaveOptions.DisableFormatting);
        }

        metadata.Add(new XElement(
            _elementName,
            new XAttribute("version", "1"),
            new XAttribute("uuid", actualUuid),
            new XAttribute("markedAt", markedAtUtc.ToUniversalTime().ToString("O"))));
        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement CreateChild(XElement parent, string name)
    {
        XElement child = new(name);
        parent.Add(child);
        return child;
    }
}
