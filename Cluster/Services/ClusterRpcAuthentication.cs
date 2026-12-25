using System.Security.Cryptography;
using System.Text;

namespace Cluster.Services;

internal static class ClusterRpcAuthentication
{
    public static bool IsAuthorized(string expectedToken, string? authorization)
    {
        if (string.IsNullOrWhiteSpace(expectedToken) || authorization is null
            || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string actualToken = authorization[7..];
        if (actualToken.Length == 0 || actualToken.Any(character => char.IsWhiteSpace(character) || character == ','))
        {
            return false;
        }

        byte[] expectedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(expectedToken));
        byte[] actualBytes = SHA256.HashData(Encoding.UTF8.GetBytes(actualToken));
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
