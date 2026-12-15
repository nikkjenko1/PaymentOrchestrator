using PaymentOrchestrator.Contracts;

namespace PaymentOrchestrator.Database;

public sealed class TransactionEvent
{
    public long Id { get; init; }
    public Guid TransactionId { get; init; }
    public Transaction Transaction { get; init; } = null!;
    public TransactionStatus Status { get; init; }
    public string? GatewayResponse { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public int WebhookAttempts { get; set; }
    public DateTimeOffset? WebhookNextAttemptAt { get; set; }
    public DateTimeOffset? WebhookDeliveredAt { get; set; }
}
