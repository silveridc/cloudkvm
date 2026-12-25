using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record VmPolicy(bool DeleteProtection = false, bool AutoStart = false, int StartupOrder = 0, int StartupDelaySeconds = 0, int ShutdownTimeoutSeconds = 60);

public sealed record VmPolicySnapshot(string Name, string Uuid, string Revision, VmPolicy Policy);

public sealed record VmOperationTarget(string Name, string Uuid);

public sealed record VmOperationResult(string Name, string Uuid, string Status, string Message);

public static class VmOperationsPolicy
{
    public const string Namespace = "urn:kvmcontrol:vm-operations";
    private static readonly XNamespace _namespace = Namespace;
    private static readonly string[] _attributes = ["version", "uuid", "deleteProtection", "autoStart", "startupOrder", "startupDelaySeconds", "shutdownTimeoutSeconds"];

    public static void Validate(VmPolicy policy)
    {
        if (policy.StartupOrder is < 0 or > 999 || policy.StartupDelaySeconds is < 0 or > 300 || policy.ShutdownTimeoutSeconds is < 1 or > 600)
        {
            throw new ArgumentException("VM policy values are outside the supported limits.", nameof(policy));
        }
    }

    public static VmPolicySnapshot Read(string xml, string name, string expectedUuid)
    {
        XElement root = Parse(xml);
        if (!Guid.TryParseExact(expectedUuid, "D", out Guid expected) || expected == Guid.Empty
            || root.Name != "domain" || root.Elements("uuid").Count() != 1 || root.Elements("name").Count() != 1
            || !Guid.TryParse(root.Element("uuid")?.Value, out Guid actual) || actual != expected
            || root.Element("name")?.Value != name || root.Elements("metadata").Count() > 1
            || root.DescendantsAndSelf().Attributes().Any(attribute => attribute.Name.Namespace == _namespace))
        {
            throw new InvalidOperationException("The persistent VM identity is invalid or has changed.");
        }

        XElement[] entries = root.Descendants().Where(element => element.Name.Namespace == _namespace).ToArray();
        VmPolicy policy = new();
        if (entries.Length != 0)
        {
            XElement entry = entries[0];
            if (entries.Length != 1 || entry.Name != _namespace + "policy" || entry.Parent?.Name != "metadata" || entry.HasElements
                || !string.IsNullOrWhiteSpace(entry.Value) || entry.Attribute("version")?.Value != "1"
                || !Guid.TryParseExact(entry.Attribute("uuid")?.Value, "D", out Guid bound) || bound != expected
                || entry.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && (attribute.Name.NamespaceName.Length != 0 || !_attributes.Contains(attribute.Name.LocalName, StringComparer.Ordinal)))
                || _attributes.Any(attribute => entry.Attribute(attribute) is null))
            {
                throw new InvalidOperationException("VM operations metadata is malformed; operations are refused.");
            }

            policy = new VmPolicy(ReadBoolean(entry, "deleteProtection"), ReadBoolean(entry, "autoStart"), ReadInteger(entry, "startupOrder"), ReadInteger(entry, "startupDelaySeconds"), ReadInteger(entry, "shutdownTimeoutSeconds"));
            try
            {
                Validate(policy);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidOperationException("VM operations metadata is outside its supported limits.", exception);
            }
        }

        return new VmPolicySnapshot(name, expected.ToString("D"), Fingerprint(root), policy);
    }

    public static string Update(string xml, string name, string uuid, string revision, VmPolicy policy)
    {
        Validate(policy);
        VmPolicySnapshot current = Read(xml, name, uuid);
        if (!string.Equals(current.Revision, revision, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The persistent VM configuration has changed. Reload its policy.");
        }

        XElement root = Parse(xml);
        XElement? metadata = root.Element("metadata");
        if (metadata is null)
        {
            metadata = new XElement("metadata");
            root.Add(metadata);
        }

        metadata.Elements(_namespace + "policy").Remove();
        metadata.Add(new XElement(
            _namespace + "policy",
            new XAttribute("version", "1"),
            new XAttribute("uuid", current.Uuid),
            new XAttribute("deleteProtection", policy.DeleteProtection ? "true" : "false"),
            new XAttribute("autoStart", policy.AutoStart ? "true" : "false"),
            new XAttribute("startupOrder", policy.StartupOrder),
            new XAttribute("startupDelaySeconds", policy.StartupDelaySeconds),
            new XAttribute("shutdownTimeoutSeconds", policy.ShutdownTimeoutSeconds)));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    public static void RequireDeletionAllowed(string xml, string name, string uuid)
    {
        if (Read(xml, name, uuid).Policy.DeleteProtection)
        {
            throw new InvalidOperationException("VM deletion protection is enabled. Disable it explicitly before deleting.");
        }
    }

    private static XElement Parse(string xml)
    {
        try
        {
            using StringReader input = new(xml);
            using XmlReader reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XElement.Load(reader);
        }
        catch (XmlException exception)
        {
            throw new InvalidOperationException("The persistent VM XML is malformed.", exception);
        }
    }

    private static string Fingerprint(XElement root)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting))));
    }

    private static bool ReadBoolean(XElement entry, string name)
    {
        return entry.Attribute(name)?.Value switch
        {
            "true" => true,
            "false" => false,
            _ => throw new InvalidOperationException("VM policy boolean metadata is malformed."),
        };
    }

    private static int ReadInteger(XElement entry, string name)
    {
        if (!int.TryParse(entry.Attribute(name)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
        {
            throw new InvalidOperationException("VM policy integer metadata is malformed.");
        }

        return value;
    }
}
