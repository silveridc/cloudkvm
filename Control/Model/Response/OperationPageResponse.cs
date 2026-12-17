namespace Control.Model.Response;

public sealed record OperationPageResponse(
    IReadOnlyList<OperationSummaryResponse> Items,
    bool HasMore,
    string? NextCursor,
    bool ScanLimitReached);
