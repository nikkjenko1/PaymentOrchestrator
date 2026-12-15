namespace PaymentOrchestrator.Database;

public sealed class GatewayAccount
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string UserId { get; init; }
    public required string GatewayCode { get; init; }
    public bool Sandbox { get; init; }
    public required string ProtectedCredentials { get; set; }
}
