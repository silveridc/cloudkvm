using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Cluster.Services;

public enum VirtualMachineOwnership
{
    None,
    Full,
    ConfigurationOnly,
    AdoptedFull,
}

// The inactive definition is authoritative. Unknown marker versions and modes never grant ownership.
public static class VirtualMachineOwnershipPolicy
{
    public const string Namespace = "urn:kvmcontrol:managed";
    private static readonly XNamespace _managedNamespace = Namespace;

    public static bool HasMarker(string xml)
    {
        return GetRoot(xml).Elements("metadata").Descendants().Any(element => element.Name.Namespace == _managedNamespace);
    }

    public static VirtualMachineOwnership GetOwnership(string xml)
    {
        XElement root = GetRoot(xml);
        XElement[] markers = root.Elements("metadata").Descendants().Where(element => element.Name.Namespace == _managedNamespace).ToArray();
        if (markers.Length != 1)
        {
            return VirtualMachineOwnership.None;
        }

        XElement marker = markers[0];
        if (marker.Name != _managedNamespace + "managed" || marker.Parent?.Name != "metadata" || marker.HasElements
            || marker.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && attribute.Name != "version" && attribute.Name != "mode" && attribute.Name != "adoption-id" && attribute.Name != "storage-fingerprint")
            || marker.Attribute("version")?.Value is not (null or "1" or "2")
            || !Guid.TryParse(root.Element("uuid")?.Value.Trim(), out Guid domainUuid) || domainUuid == Guid.Empty
            || !Guid.TryParse(marker.Value.Trim(), out Guid managedUuid) || managedUuid == Guid.Empty || managedUuid != domainUuid)
        {
            return VirtualMachineOwnership.None;
        }

        return marker.Attribute("mode")?.Value switch
        {
            null when (marker.Attribute("version")?.Value is null or "1")
                && marker.Attribute("adoption-id") is null && marker.Attribute("storage-fingerprint") is null => VirtualMachineOwnership.Full,
            "configuration-only" when marker.Attribute("version")?.Value == "1"
                && marker.Attribute("adoption-id") is null && marker.Attribute("storage-fingerprint") is null => VirtualMachineOwnership.ConfigurationOnly,
            "full" when marker.Attribute("version")?.Value == "2"
                && Guid.TryParse(marker.Attribute("adoption-id")?.Value, out Guid adoptionId) && adoptionId != Guid.Empty
                && marker.Attribute("storage-fingerprint")?.Value is { Length: 64 } fingerprint
                && fingerprint.All(Uri.IsHexDigit) => VirtualMachineOwnership.AdoptedFull,
            _ => VirtualMachineOwnership.None,
        };
    }

    public static VirtualMachineOwnership Resolve(string persistentXml, string? liveXml)
    {
        VirtualMachineOwnership ownership = GetOwnership(persistentXml);
        if (liveXml is not null
            && (!Guid.TryParse(GetRoot(persistentXml).Element("uuid")?.Value.Trim(), out Guid persistentUuid)
                || !Guid.TryParse(GetRoot(liveXml).Element("uuid")?.Value.Trim(), out Guid liveUuid)
                || persistentUuid != liveUuid))
        {
            return VirtualMachineOwnership.None;
        }

        if (liveXml is not null && HasMarker(liveXml))
        {
            VirtualMachineOwnership liveOwnership = GetOwnership(liveXml);
            bool expectedUpgradePair = ownership == VirtualMachineOwnership.AdoptedFull && liveOwnership == VirtualMachineOwnership.ConfigurationOnly;
            if ((liveOwnership != ownership && !expectedUpgradePair) || ownership == VirtualMachineOwnership.None
                || (ownership == VirtualMachineOwnership.AdoptedFull && liveOwnership == VirtualMachineOwnership.AdoptedFull
                    && GetFullAdoptionMarker(persistentXml) != GetFullAdoptionMarker(liveXml)))
            {
                return VirtualMachineOwnership.None;
            }
        }

        return ownership;
    }

    public static string CreateConfigurationOnlyMarker(string uuid)
    {
        if (!Guid.TryParse(uuid, out Guid parsed) || parsed == Guid.Empty)
        {
            throw new ArgumentException("A valid virtual machine UUID is required.", nameof(uuid));
        }

        return new XElement(_managedNamespace + "managed", new XAttribute("version", "1"), new XAttribute("mode", "configuration-only"), parsed.ToString()).ToString(SaveOptions.DisableFormatting);
    }

    public static string CreateFullAdoptionMarker(string uuid, string adoptionId, string storageFingerprint)
    {
        if (!Guid.TryParse(uuid, out Guid parsedUuid) || parsedUuid == Guid.Empty
            || !Guid.TryParse(adoptionId, out Guid parsedAdoptionId) || parsedAdoptionId == Guid.Empty
            || storageFingerprint.Length != 64 || !storageFingerprint.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("A valid UUID, adoption ID and storage fingerprint are required.");
        }

        return new XElement(
            _managedNamespace + "managed",
            new XAttribute("version", "2"),
            new XAttribute("mode", "full"),
            new XAttribute("adoption-id", parsedAdoptionId.ToString()),
            new XAttribute("storage-fingerprint", storageFingerprint.ToLowerInvariant()),
            parsedUuid.ToString()).ToString(SaveOptions.DisableFormatting);
    }

    public static XElementMarker GetFullAdoptionMarker(string xml)
    {
        XElement root = GetRoot(xml);
        XElement marker = root.Elements("metadata").Elements(_managedNamespace + "managed").SingleOrDefault()
            ?? throw new InvalidOperationException("The full adoption marker is missing.");
        if (GetOwnership(xml) != VirtualMachineOwnership.AdoptedFull)
        {
            throw new InvalidOperationException("The full adoption marker is invalid.");
        }

        return new XElementMarker(marker.Attribute("adoption-id")!.Value, marker.Attribute("storage-fingerprint")!.Value.ToLowerInvariant());
    }

    // Excludes recognized adoption markers so the original request and upgrade can be retried safely.
    // All guest configuration and other namespaces remain part of the precondition.
    public static string Fingerprint(string xml)
    {
        XElement root = GetRoot(xml);
        if (GetOwnership(xml) is VirtualMachineOwnership.ConfigurationOnly or VirtualMachineOwnership.AdoptedFull)
        {
            root.Elements("metadata").Elements(_managedNamespace + "managed").Remove();
        }

        root.Elements("metadata").Where(element => !element.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration)
            && element.Nodes().All(node => node is XText text && string.IsNullOrWhiteSpace(text.Value))).Remove();

        StringBuilder canonical = new();
        AppendCanonical(root, canonical);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

    public static void RequireFull(VirshVirtualMachine virtualMachine)
    {
        if (virtualMachine.ConfigOnly)
        {
            throw new InvalidOperationException("Configuration-only virtual machines do not grant storage, deletion or console ownership.");
        }
    }

    private static XElement GetRoot(string xml)
    {
        XElement root = XDocument.Parse(xml, LoadOptions.None).Root ?? throw new InvalidOperationException("The domain XML is missing.");
        if (root.Name != "domain")
        {
            throw new InvalidOperationException("The domain XML is invalid.");
        }

        return root;
    }

    private static void AppendCanonical(XElement element, StringBuilder builder)
    {
        AppendValue(builder, element.Name.ToString());
        foreach (XAttribute attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).OrderBy(attribute => attribute.Name.ToString(), StringComparer.Ordinal))
        {
            builder.Append('A');
            AppendValue(builder, attribute.Name.ToString());
            AppendValue(builder, attribute.Value);
        }

        builder.Append('[');
        foreach (XNode node in element.Nodes())
        {
            switch (node)
            {
                case XElement child:
                    builder.Append('E');
                    AppendCanonical(child, builder);
                    break;
                case XText text when !string.IsNullOrWhiteSpace(text.Value) || !element.Elements().Any():
                    builder.Append('T');
                    AppendValue(builder, text.Value);
                    break;
                case XText:
                    break;
                default:
                    builder.Append('N');
                    AppendValue(builder, node.ToString(SaveOptions.DisableFormatting));
                    break;
            }
        }

        builder.Append(']');
    }

    private static void AppendValue(StringBuilder builder, string value)
    {
        builder.Append(value.Length).Append(':').Append(value);
    }
}
