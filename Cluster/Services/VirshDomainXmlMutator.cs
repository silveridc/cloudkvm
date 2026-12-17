using System.Globalization;
using System.Xml.Linq;

namespace Cluster.Services;

// Changes only CPU and memory so redefine preserves the rest of the domain without undefine.
public static class VirshDomainXmlMutator
{
    // Writes memory/currentMemory in KiB and removes vcpu's current attribute.
    // Returns unformatted XML suitable for virsh define.
    public static string WithCpuAndMemory(string xml, uint virtualCpuCount, ulong memoryKiB)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.None);
        XElement? root = document.Root;
        if (root is null || root.Name.LocalName != "domain")
        {
            throw new InvalidOperationException("The domain XML does not contain a domain element.");
        }

        string memoryKiBText = memoryKiB.ToString(CultureInfo.InvariantCulture);
        XElement memory = root.Element("memory") ?? throw new InvalidOperationException("The domain XML does not contain a memory element.");
        SetKiBValue(memory, memoryKiBText);
        XElement? currentMemory = root.Element("currentMemory");
        if (currentMemory is null)
        {
            currentMemory = new XElement("currentMemory");
            memory.AddAfterSelf(currentMemory);
        }

        SetKiBValue(currentMemory, memoryKiBText);

        XElement vcpu = root.Element("vcpu") ?? throw new InvalidOperationException("The domain XML does not contain a vcpu element.");
        vcpu.Value = virtualCpuCount.ToString(CultureInfo.InvariantCulture);
        vcpu.Attribute("current")?.Remove();

        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static void SetKiBValue(XElement element, string memoryKiBText)
    {
        element.SetValue(memoryKiBText);
        element.SetAttributeValue("unit", "KiB");
    }
}
