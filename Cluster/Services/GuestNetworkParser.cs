using Kvm.Protos;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cluster.Services;

internal static class GuestNetworkParser
{
    internal static IReadOnlyList<GuestNetworkInterface> Parse(ReadOnlyMemory<byte> output)
    {
        using JsonDocument document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 12 });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _)
            || !root.TryGetProperty("return", out JsonElement interfaces) || interfaces.ValueKind != JsonValueKind.Array
            || interfaces.GetArrayLength() > 64)
        {
            throw new InvalidDataException();
        }

        List<GuestNetworkInterface> result = [];
        foreach (JsonElement item in interfaces.EnumerateArray())
        {
            string? name = Text(item, "name");
            if (!IsDeviceName(name))
            {
                continue;
            }

            GuestNetworkInterface nic = new() { Name = name, Mac = Mac(Text(item, "hardware-address")) };
            if (item.TryGetProperty("ip-addresses", out JsonElement addresses))
            {
                if (addresses.ValueKind != JsonValueKind.Array || addresses.GetArrayLength() > 64)
                {
                    throw new InvalidDataException();
                }

                foreach (JsonElement entry in addresses.EnumerateArray())
                {
                    string? cidr = ReadAddress(entry);
                    if (cidr is not null && !nic.Addresses.Contains(cidr))
                    {
                        nic.Addresses.Add(cidr);
                    }
                }
            }

            result.Add(nic);
        }

        return result;
    }

    internal static bool IsDeviceName([NotNullWhen(true)] string? name)
    {
        return name is { Length: > 0 and <= 63 } && name == name.Trim()
            && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' or ':' or '@' or ' ');
    }

    internal static string Mac(string? value)
    {
        return value is { Length: 17 } && Regex.IsMatch(value, "^[0-9a-fA-F]{2}(:[0-9a-fA-F]{2}){5}$", RegexOptions.CultureInvariant)
            ? value.ToLowerInvariant() : string.Empty;
    }

    private static string? ReadAddress(JsonElement entry)
    {
        string? value = Text(entry, "ip-address");
        if (value is not { Length: > 0 and <= 45 } || value.Contains('%') || !IPAddress.TryParse(value, out IPAddress? address)
            || !entry.TryGetProperty("prefix", out JsonElement mask) || mask.ValueKind != JsonValueKind.Number
            || !mask.TryGetInt32(out int prefix) || prefix < 0)
        {
            return null;
        }

        bool ipv4 = address.AddressFamily == AddressFamily.InterNetwork;
        if (Text(entry, "ip-address-type") != (ipv4 ? "ipv4" : "ipv6") || prefix > (ipv4 ? 32 : 128)
            || (ipv4 && address.ToString() != value))
        {
            return null;
        }

        return $"{address}/{prefix}";
    }

    private static string? Text(JsonElement element, string key)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out JsonElement property)
            && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    }
}
