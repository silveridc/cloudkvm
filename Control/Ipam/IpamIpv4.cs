using Control.Resources;
using System.Globalization;

namespace Control.Ipam;

public readonly record struct IpamIpv4Cidr(uint Network, uint Broadcast, int PrefixLength)
{
    public bool Contains(uint address)
    {
        return address >= Network && address <= Broadcast;
    }

    public bool Overlaps(IpamIpv4Cidr other)
    {
        return Network <= other.Broadcast && other.Network <= Broadcast;
    }

    public bool IsUsable(uint address)
    {
        // /31 and /32 are intentionally unsupported for guest pools.
        return PrefixLength <= 30 && address > Network && address < Broadcast && IpamIpv4.IsUnicast(address);
    }

    public override string ToString()
    {
        return $"{IpamIpv4.Format(Network)}/{PrefixLength}";
    }
}

public static class IpamIpv4
{
    public static uint Parse(string text)
    {
        string[] parts = (text ?? string.Empty).Split('.');
        if (parts.Length != 4)
        {
            throw Invalid();
        }

        uint value = 0;
        foreach (string part in parts)
        {
            if (part.Length is < 1 or > 3 || (part.Length > 1 && part[0] == '0') || !byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out byte octet))
            {
                throw Invalid();
            }

            value = (value << 8) | octet;
        }

        return value;
    }

    public static IpamIpv4Cidr ParseCidr(string text)
    {
        string[] parts = (text ?? string.Empty).Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) || prefix is < 0 or > 30 || parts[1] != prefix.ToString(CultureInfo.InvariantCulture))
        {
            throw new ResourceException("IPv4 pool CIDR must use a prefix from /0 through /30.", 400);
        }

        uint address = Parse(parts[0]);
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        uint network = address & mask;
        if (network != address)
        {
            throw new ResourceException("Pool CIDR must use its network address.", 400);
        }

        return new IpamIpv4Cidr(network, network | ~mask, prefix);
    }

    public static string Format(uint address)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{address >> 24}.{(address >> 16) & 255}.{(address >> 8) & 255}.{address & 255}");
    }

    public static bool IsUnicast(uint address)
    {
        uint first = address >> 24;
        return first is > 0 and < 224 and not 127 && (address & 0xffff0000) != 0xa9fe0000;
    }

    private static ResourceException Invalid()
    {
        return new ResourceException("A canonical dotted-decimal IPv4 address is required.", 400);
    }
}
