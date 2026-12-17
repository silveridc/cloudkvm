namespace Control.Security;

public static class AdminApiPath
{
    public const string V1Prefix = "/api/v1/admin";

    public static bool IsAdminApiPath(PathString path)
    {
        string[]? segments = GetAdminSegments(path);
        return segments is not null;
    }

    public static bool IsAdminClusterPath(PathString path)
    {
        string[]? segments = GetAdminSegments(path);
        return segments is not null
            && segments.Length >= 4
            && segments[3].Equals("clusters", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMetadataOnlyPath(PathString path)
    {
        string[]? segments = GetAdminSegments(path);
        return segments is not null
            && segments.Length == 8
            && segments[3].Equals("clusters", StringComparison.OrdinalIgnoreCase)
            && segments[5].Equals("vms", StringComparison.OrdinalIgnoreCase)
            && segments[7].Equals("metadata", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsVersionSegment(ReadOnlySpan<char> segment)
    {
        if (segment.Length < 2 || (segment[0] != 'v' && segment[0] != 'V'))
        {
            return false;
        }

        ReadOnlySpan<char> rest = segment[1..];
        bool seenDot = false;
        for (int index = 0; index < rest.Length; index++)
        {
            char ch = rest[index];
            if (char.IsAsciiDigit(ch))
            {
                continue;
            }

            if (ch == '.' && !seenDot && index > 0 && index < rest.Length - 1)
            {
                seenDot = true;
                continue;
            }

            return false;
        }

        return true;
    }

    private static string[]? GetAdminSegments(PathString path)
    {
        string[] segments = (path.Value ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 3)
        {
            return null;
        }

        if (!segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            || !IsVersionSegment(segments[1])
            || !segments[2].Equals("admin", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return segments;
    }
}
