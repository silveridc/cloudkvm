namespace Control.Model;

public sealed class OperationPageQuery
{
    public int Limit { get; set; } = 50;

    public string? Type { get; set; }

    public OperationStatus? Status { get; set; }

    public string? ActorId { get; set; }

    public string? Target { get; set; }

    // Inclusive UTC creation-time bounds; no snapshot isolation is promised for mutable status.
    public DateTimeOffset? From { get; set; }

    public DateTimeOffset? To { get; set; }

    public string? Cursor { get; set; }
}

public sealed record OperationPage(
    IReadOnlyList<ControlOperation> Items,
    bool HasMore,
    string? NextCursor,
    bool ScanLimitReached);
