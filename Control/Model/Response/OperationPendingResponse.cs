namespace Control.Model.Response;

public sealed record OperationPendingResponse(IReadOnlyList<OperationPendingItem> Items, string? NextCursor);

public sealed record OperationPendingItem(
    string Id,
    string Target,
    string State,
    long Revision,
    DateTimeOffset UpdatedAt,
    string? OperationId = null);
