namespace Control.Services;

// Online means the last successful sample is within the allowed number of poll intervals.
public static class MetricsOnlineEvaluator
{
    public static bool IsOnline(DateTimeOffset? lastSeenUtc, DateTimeOffset nowUtc, TimeSpan pollInterval, int offlineAfterMissedPolls)
    {
        if (lastSeenUtc is not { } lastSeen || pollInterval <= TimeSpan.Zero || offlineAfterMissedPolls < 1)
        {
            return false;
        }

        return nowUtc - lastSeen <= TimeSpan.FromTicks(pollInterval.Ticks * offlineAfterMissedPolls);
    }
}
