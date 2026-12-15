using System.Text.Json.Serialization;

namespace PaymentOrchestrator.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<TransactionOperation>))]
public enum TransactionOperation { Debit, Refund, Register, Void, Deregister }

[JsonConverter(typeof(JsonStringEnumConverter<TransactionStatus>))]
public enum TransactionStatus { Pending, RedirectRequired, Succeeded, Declined, Failed }

public sealed record GatewayTransactionResponse(
    Guid? TransactionId,
    TransactionStatus Status,
    string? RedirectUrl = null,
    string? ErrorMessage = null,
    Guid? CardId = null)
{
    public static GatewayTransactionResponse RejectedBeforeGateway(string errorMessage, Guid? cardId = null)
    {
        return new GatewayTransactionResponse(null, TransactionStatus.Failed, ErrorMessage: errorMessage, CardId: cardId);
    }
}

public sealed record TransactionResponse(
    Guid Id,
    Guid? ParentId,
    string GatewayCode,
    TransactionOperation Operation,
    TransactionStatus Status,
    decimal? Amount,
    string? Currency,
    string? MerchantReference,
    string? RedirectUrl,
    string? Error,
    DateTimeOffset CreatedAt);
