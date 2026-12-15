using System.ComponentModel.DataAnnotations;

namespace PaymentOrchestrator.Contracts;

public sealed record CreatePaymentLinkRequest(Guid GatewayAccountId, [Required][Reference] string MerchantReference, [Money] decimal Fare);

public sealed record RefundRequest([Money] decimal? Amount);
