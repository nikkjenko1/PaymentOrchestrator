using PaymentOrchestrator.Contracts;

namespace PaymentOrchestrator.Database;

public sealed class Transaction
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid GatewayAccountId { get; init; }
    public GatewayAccount Account { get; init; } = null!;
    public Guid? ParentId { get; init; }
    public Transaction? Parent { get; init; }
    public TransactionOperation Operation { get; init; }
    public TransactionStatus Status { get; private set; }
    public decimal? Amount { get; init; }
    public string? Currency { get; init; }
    public string? MerchantReference { get; init; }
    public string? GatewayId { get; set; }
    public string? GatewayPaymentId { get; set; }
    public string? RedirectUrl { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public List<TransactionEvent> Events { get; } = [];

    private const string IdFormatSentToGateway = "N";

    public string IdSentToGateway => Id.ToString(IdFormatSentToGateway);

    public static bool TryParseIdSentToGateway(string? value, out Guid id)
    {
        return Guid.TryParseExact(value, IdFormatSentToGateway, out id);
    }

    public static Transaction Start(
        GatewayAccount account, TransactionOperation operation, Guid? parentId = null,
        string? merchantReference = null, decimal? amount = null, string? currency = null)
    {
        Transaction transaction = new()
        {
            Account = account,
            GatewayAccountId = account.Id,
            ParentId = parentId,
            Operation = operation,
            MerchantReference = merchantReference,
            Amount = amount,
            Currency = currency
        };
        transaction.RecordStatus(TransactionStatus.Pending, null);
        return transaction;
    }

    public void RecordStatus(TransactionStatus status, string? gatewayResponse)
    {
        Status = status;
        Events.Add(new TransactionEvent { Status = status, GatewayResponse = gatewayResponse });
    }

    public GatewayTransactionResponse ToResponse(Guid? cardId = null)
    {
        return new GatewayTransactionResponse(Id, Status, RedirectUrl, Error, cardId);
    }

    public GatewayTransactionResponse ToConflictResponse(Guid? cardId = null)
    {
        return ToResponse(cardId) with { Status = TransactionStatus.Pending, ErrorMessage = "The transaction changed at the same time. Refresh its status." };
    }
}
