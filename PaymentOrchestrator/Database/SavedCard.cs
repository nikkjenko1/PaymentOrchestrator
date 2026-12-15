using PaymentOrchestrator.Contracts;

namespace PaymentOrchestrator.Database;

public sealed class SavedCard
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid GatewayAccountId { get; init; }
    public GatewayAccount Account { get; init; } = null!;
    public Guid RegistrationTransactionId { get; init; }
    public required string CustomerReference { get; init; }
    public SavedCardStatus Status { get; set; }
    public string? GatewayToken { get; set; }
    public string? Brand { get; set; }
    public string? Last4 { get; set; }
    public string? ExpiryMonth { get; set; }
    public string? ExpiryYear { get; set; }
    public string? CardHolder { get; set; }
    public required string ProtectedCustomer { get; set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
