using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace PaymentOrchestrator.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<SavedCardStatus>))]
public enum SavedCardStatus { Pending, Active, Failed, Deregistered }

public sealed record AllSecureCustomer(
    string? FirstName,
    string? LastName,
    string? Email,
    string? BillingAddress1,
    string? BillingCity,
    string? BillingPostcode,
    string? BillingCountry = null,
    string? Identification = null);

public sealed record RegisterAllSecureCardRequest(
    Guid GatewayAccountId,
    [Required][Reference] string CustomerReference,
    [Required] string TransactionToken,
    [Money] decimal Amount,
    [Required] string Currency,
    [Required] AllSecureCustomer Customer,
    string? Language = null);

public sealed record DebitSavedCardRequest([Required][Reference] string MerchantReference, [Money] decimal Amount, [Required] string Currency);

public sealed record SavedCardResponse(
    Guid Id,
    Guid GatewayAccountId,
    string CustomerReference,
    SavedCardStatus Status,
    string? Brand,
    string? Last4,
    string? ExpiryMonth,
    string? ExpiryYear,
    string? CardHolder,
    DateTimeOffset CreatedAt);
