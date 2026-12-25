namespace Cluster.Services;

// Contains only sessions already claimed by an authenticated gateway request.
public sealed class WebsockifyTokenStore
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, Entry> _tokens = new(StringComparer.Ordinal);

    public void Register(VncConsoleSession session, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _tokens.Add(session.Id, new Entry(session, cancellationToken));
        }
    }

    public int? Take(string token)
    {
        if (!IsSessionId(token))
        {
            return null;
        }

        lock (_sync)
        {
            if (!_tokens.Remove(token, out Entry? entry)
                || entry.CancellationToken.IsCancellationRequested || entry.Session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                return null;
            }

            return entry.Session.VncPort;
        }
    }

    public void Remove(string token)
    {
        lock (_sync)
        {
            _tokens.Remove(token);
        }
    }

    public static bool IsSessionId(string? token)
    {
        return token is { Length: 64 } && token.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private sealed record Entry(VncConsoleSession Session, CancellationToken CancellationToken);
}
