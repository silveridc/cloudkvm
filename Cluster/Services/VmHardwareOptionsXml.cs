using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record VmHardwareOptionsSnapshot(
    string Revision,
    IReadOnlyList<string> BootOrder,
    string MachineType,
    string Bios,
    string CpuMode,
    string CpuModel,
    bool IsTemplate);

public sealed record VmHardwareOptionsUpdate(
    string ExpectedRevision,
    IReadOnlyList<string>? BootOrder,
    string? MachineType,
    string? Bios,
    string? CpuMode,
    string? CpuModel);

// Reads and updates boot order, machine type, BIOS firmware and CPU mode on inactive domain XML.
public static class VmHardwareOptionsXml
{
    private static readonly Regex _cpuModelPattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> _allowedBootDevices = new(StringComparer.Ordinal) { "hd", "cdrom", "network" };
    private static readonly HashSet<string> _allowedMachineTypes = new(StringComparer.Ordinal) { "q35", "pc" };
    private static readonly HashSet<string> _allowedCpuModes = new(StringComparer.Ordinal) { "host-passthrough", "host-model", "custom" };

    public static string ComputeRevision(string xml)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
    }

    public static VmHardwareOptionsSnapshot Read(string xml, string expectedName, string expectedUuid)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.None);
        XElement root = VerifyDomain(document.Root, expectedName, expectedUuid);
        XElement? os = root.Element("os");
        XElement? type = os?.Element("type");
        string rawMachine = type?.Attribute("machine")?.Value ?? "q35";
        string machine = NormalizeMachine(rawMachine);
        string bios = os?.Element("loader") is not null ? "ovmf" : "seabios";

        List<string> bootOrder = ReadBootOrder(root);
        XElement? cpu = root.Element("cpu");
        string cpuMode = cpu?.Attribute("mode")?.Value ?? "host-passthrough";
        string cpuModel = cpu?.Element("model")?.Value ?? string.Empty;
        bool isTemplate = VmTemplateMetadata.Read(xml, expectedUuid).IsTemplate;

        return new VmHardwareOptionsSnapshot(
            ComputeRevision(xml),
            bootOrder,
            machine,
            bios,
            cpuMode,
            cpuModel,
            isTemplate);
    }

    public static string Apply(
        string xml,
        string expectedName,
        string expectedUuid,
        VmHardwareOptionsUpdate update,
        string ovmfCodePath,
        string ovmfVarsTemplatePath,
        string? existingVarsPath)
    {
        string currentRevision = ComputeRevision(xml);
        if (!string.Equals(currentRevision, update.ExpectedRevision, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The virtual machine hardware configuration revision has changed.");
        }

        XDocument document = XDocument.Parse(xml, LoadOptions.None);
        XElement root = VerifyDomain(document.Root, expectedName, expectedUuid);
        XElement os = root.Element("os") ?? throw new InvalidOperationException("The domain XML does not contain an os element.");
        XElement type = os.Element("type") ?? throw new InvalidOperationException("The domain XML does not contain an os/type element.");

        if (update.MachineType is not null)
        {
            string machine = update.MachineType.Trim().ToLowerInvariant();
            if (!_allowedMachineTypes.Contains(machine))
            {
                throw new ArgumentException("Machine type must be 'q35' or 'pc'.", nameof(update));
            }

            type.SetAttributeValue("machine", machine);
        }

        if (update.Bios is not null)
        {
            string bios = update.Bios.Trim().ToLowerInvariant();
            if (bios == "ovmf")
            {
                if (os.Element("loader") is null)
                {
                    os.Add(new XElement(
                        "loader",
                        new XAttribute("readonly", "yes"),
                        new XAttribute("type", "pflash"),
                        ovmfCodePath));
                }

                if (os.Element("nvram") is null)
                {
                    XElement nvram = new("nvram");
                    if (!string.IsNullOrWhiteSpace(existingVarsPath))
                    {
                        nvram.Value = existingVarsPath;
                    }
                    else
                    {
                        nvram.SetAttributeValue("template", ovmfVarsTemplatePath);
                    }

                    os.Add(nvram);
                }
            }
            else if (bios == "seabios")
            {
                os.Element("loader")?.Remove();
                os.Element("nvram")?.Remove();
            }
            else
            {
                throw new ArgumentException("BIOS must be 'ovmf' or 'seabios'.", nameof(update));
            }
        }

        if (update.BootOrder is not null)
        {
            if (update.BootOrder.Count is 0 or > 3)
            {
                throw new ArgumentException("Boot order must contain 1 to 3 devices.", nameof(update));
            }

            string[] normalized = update.BootOrder.Select(item => item.Trim().ToLowerInvariant()).ToArray();
            if (normalized.Any(item => !_allowedBootDevices.Contains(item)) || normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length)
            {
                throw new ArgumentException("Boot order must contain distinct values from hd, cdrom, network.", nameof(update));
            }

            // Clear per-device <boot order="..."/> flags before writing <os><boot dev="..."/></os>.
            root.Element("devices")?.Elements().Elements("boot").Remove();
            os.Elements("boot").Remove();
            foreach (string device in normalized)
            {
                os.Add(new XElement("boot", new XAttribute("dev", device)));
            }
        }

        if (update.CpuMode is not null)
        {
            string mode = update.CpuMode.Trim().ToLowerInvariant();
            if (!_allowedCpuModes.Contains(mode))
            {
                throw new ArgumentException("CPU mode must be host-passthrough, host-model, or custom.", nameof(update));
            }

            XElement? cpu = root.Element("cpu");
            if (cpu is null)
            {
                cpu = new XElement("cpu");
                root.Add(cpu);
            }

            cpu.SetAttributeValue("mode", mode);
            cpu.Elements("model").Remove();
            if (mode == "custom")
            {
                string model = update.CpuModel?.Trim() ?? string.Empty;
                if (!_cpuModelPattern.IsMatch(model))
                {
                    throw new ArgumentException("A valid CPU model name is required when cpuMode is 'custom'.", nameof(update));
                }

                cpu.Add(new XElement("model", new XAttribute("fallback", "forbid"), model));
            }
        }

        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static List<string> ReadBootOrder(XElement root)
    {
        List<string> osBoots = root.Element("os")?.Elements("boot")
            .Select(element => element.Attribute("dev")?.Value?.ToLowerInvariant())
            .Where(value => !string.IsNullOrEmpty(value))
            .Select(value => value!)
            .ToList() ?? [];
        if (osBoots.Count > 0)
        {
            return osBoots;
        }

        // Fall back to per-device boot order attributes when present.
        List<string> ordered = root.Element("devices")?.Elements()
            .Select(element => (Device: element, Order: element.Element("boot")?.Attribute("order")?.Value))
            .Where(entry => int.TryParse(entry.Order, out _))
            .OrderBy(entry => int.Parse(entry.Order!))
            .Select(entry => entry.Device.Name.LocalName switch
            {
                "disk" => entry.Device.Attribute("device")?.Value == "cdrom" ? "cdrom" : "hd",
                "interface" => "network",
                _ => string.Empty,
            })
            .Where(value => !string.IsNullOrEmpty(value))
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];
        return ordered.Count > 0 ? ordered : ["hd"];
    }

    private static string NormalizeMachine(string rawMachine)
    {
        if (rawMachine.StartsWith("pc-q35", StringComparison.OrdinalIgnoreCase) || rawMachine.Equals("q35", StringComparison.OrdinalIgnoreCase))
        {
            return "q35";
        }

        if (rawMachine.StartsWith("pc-i440fx", StringComparison.OrdinalIgnoreCase) || rawMachine.Equals("pc", StringComparison.OrdinalIgnoreCase))
        {
            return "pc";
        }

        return rawMachine;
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
