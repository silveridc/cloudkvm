namespace Control.Model.Response;

public sealed record HostDiagnosticsResponse(
    string Node,
    DateTimeOffset ObservedAt,
    int Minutes,
    int Lines,
    string SystemdStatus,
    string JournalStatus,
    bool Truncated,
    IReadOnlyList<HostDiagnosticsUnitResponse> Units,
    IReadOnlyList<HostDiagnosticsJournalEntryResponse> Journal);

public sealed record HostDiagnosticsUnitResponse(string Unit, string Availability, string LoadState, string ActiveState, string SubState);

public sealed record HostDiagnosticsJournalEntryResponse(DateTimeOffset Timestamp, string Unit, int? Priority, string Category);
