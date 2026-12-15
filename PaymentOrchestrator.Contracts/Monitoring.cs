namespace PaymentOrchestrator.Contracts;

public sealed record MonitoringResponse(
    bool Available, string? Error, IReadOnlyList<ScrapeTargetResponse> Targets, IReadOnlyList<AlertResponse> Alerts, DateTimeOffset CheckedAt);

public sealed record ScrapeTargetResponse(string Job, string Instance, string Health, bool? ProbeSuccess, string? LastError, DateTimeOffset? LastScrape);

public sealed record AlertResponse(string Name, string? Severity, string State, string? Summary, DateTimeOffset ActiveAt);
