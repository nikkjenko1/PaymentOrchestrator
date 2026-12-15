namespace PaymentOrchestrator.Contracts;

public sealed record GatewayDocsResponse(
    string Gateway, string Title, string Url, bool Reachable, int? StatusCode, long ElapsedMilliseconds, string? Error, DateTimeOffset CheckedAt);
