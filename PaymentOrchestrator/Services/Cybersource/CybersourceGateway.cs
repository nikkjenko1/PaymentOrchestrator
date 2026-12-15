using Microsoft.EntityFrameworkCore;
using PaymentOrchestrator.Contracts;
using PaymentOrchestrator.Database;
using System.Text.Json.Nodes;

namespace PaymentOrchestrator.Services.Cybersource;

public sealed class CybersourceGateway(
    AppDbContext db,
    IConfiguration configuration,
    ILogger<CybersourceGateway> logger)
{
    // ==================== Settings ====================

    private const string DefaultCurrency = "TZS";
    private const decimal DefaultSurchargePercent = 2;
    private const string ReasonPayerMustComplete3DSecure = "475";
    private const string ReasonAcceptedPaymentIfAuthorizationRan = "100";
    private const string ReasonGatewaySystemError = "150";
    private const string ReasonGatewayTimeout = "250";
    private static readonly string[] RefundServiceNameParts = ["credit", "refund", "void", "reversal"];

    // ==================== Payment links, status refresh, refunds ====================

    public async Task<GatewayTransactionResponse?> CreatePaymentLinkAsync(string userId, CreatePaymentLinkRequest request)
    {
        GatewayAccount? account = await db.GatewayAccounts.FirstOrDefaultAsync(
            a => a.Id == request.GatewayAccountId && a.UserId == userId && a.GatewayCode == GatewayCodes.Cybersource);
        if (account is null)
        {
            return null;
        }

        string currency = configuration["Cybersource:Currency"] ?? DefaultCurrency;
        decimal fare = request.Fare;
        decimal surcharge = SurchargeFor(fare);
        decimal fareWithSurcharge = fare + surcharge;

        Transaction payment = Transaction.Start(
            account, TransactionOperation.Debit, merchantReference: request.MerchantReference, amount: fareWithSurcharge, currency: currency);
        db.Transactions.Add(payment);
        await db.SaveChangesAsync();

        List<object> lineItems = [new { productName = $"Taxi_Ride_{request.MerchantReference}", unitPrice = OutboundHttp.FormatAmount(fare), quantity = "1" }];
        if (surcharge > 0)
        {
            lineItems.Add(new { productName = "Payment_Processing_Fee", unitPrice = OutboundHttp.FormatAmount(surcharge), quantity = "1" });
        }

        var body = new
        {
            clientReferenceInformation = new { code = payment.IdSentToGateway },
            processingInformation = new { linkType = "PURCHASE", capture = true },
            purchaseInformation = new { purchaseNumber = $"{request.MerchantReference}{DateTime.UtcNow:yyyyMMddHHmmss}" },
            orderInformation = new { amountDetails = new { totalAmount = OutboundHttp.FormatAmount(fareWithSurcharge), currency }, lineItems }
        };

        GatewayCall call = await SendAsync(account, "/ipl/v2/payment-links", body);
        payment.Error = call.Error;
        if (call.Outcome == CallOutcome.Rejected)
        {
            payment.RecordStatus(TransactionStatus.Failed, call.Content);
        }
        else if (call.Outcome == CallOutcome.Answered)
        {
            payment.GatewayId = call.Answer?["id"]?.ToString();
            payment.RedirectUrl = ActivePaymentLink(call.Answer);
            if (payment.RedirectUrl is null)
            {
                payment.Error = "The gateway made the link, but the link is not ACTIVE.";
                payment.RecordStatus(TransactionStatus.Failed, call.Content);
            }
            else
            {
                payment.RecordStatus(TransactionStatus.RedirectRequired, call.Content);
            }
        }

        return await db.TrySaveAsync() ? payment.ToResponse() : payment.ToConflictResponse();
    }

    public async Task<GatewayTransactionResponse?> RefreshStatusAsync(string userId, Guid transactionId)
    {
        if (await FindPaymentAsync(userId, transactionId) is not { } payment)
        {
            return null;
        }

        var search = new { query = $"clientReferenceInformation.code:{payment.IdSentToGateway}", offset = 0, sort = "submitTimeUtc:desc", limit = 25 };
        GatewayCall call = await SendAsync(payment.Account, "/tss/v2/searches", search);
        if (call.Outcome != CallOutcome.Answered)
        {
            return payment.ToResponse() with { ErrorMessage = call.Error };
        }

        JsonNode? paymentSummary = TransactionSummaries(call.Answer).FirstOrDefault(summary => !IsRefund(summary));
        if (paymentSummary is null || StatusFromSummary(paymentSummary) is not { } newStatus)
        {
            return payment.ToResponse();
        }

        string? gatewayPaymentId = paymentSummary["id"]?.ToString();
        if (newStatus == payment.Status && gatewayPaymentId == payment.GatewayPaymentId)
        {
            return payment.ToResponse();
        }

        payment.GatewayPaymentId = gatewayPaymentId;
        payment.RecordStatus(newStatus, paymentSummary.ToJsonString());
        return await db.TrySaveAsync() ? payment.ToResponse() : payment.ToConflictResponse();
    }

    public async Task<GatewayTransactionResponse?> RefundAsync(string userId, Guid transactionId, RefundRequest request)
    {
        if (await FindPaymentAsync(userId, transactionId) is not { } payment)
        {
            return null;
        }

        if (payment.Status != TransactionStatus.Succeeded || payment.GatewayPaymentId is null || payment.Amount is not { } paid)
        {
            return GatewayTransactionResponse.RejectedBeforeGateway("Only a succeeded payment can be refunded.");
        }

        decimal refundable = paid - await AmountRefundedOrInProgressAsync(payment);
        decimal amount = request.Amount ?? refundable;
        if (amount <= 0 || amount > refundable)
        {
            return GatewayTransactionResponse.RejectedBeforeGateway(
                $"The refund must be more than zero and at most {OutboundHttp.FormatAmount(refundable)} {payment.Currency}.");
        }

        Transaction refund = Transaction.Start(payment.Account, TransactionOperation.Refund, payment.Id, payment.MerchantReference, amount, payment.Currency);
        db.Transactions.Add(refund);
        UpdatePaymentRowSoAParallelRefundFailsItsVersionCheck(payment);
        if (!await db.TrySaveAsync())
        {
            return GatewayTransactionResponse.RejectedBeforeGateway("The payment changed at the same time. Try the refund again.");
        }

        var body = new
        {
            clientReferenceInformation = new { code = payment.IdSentToGateway },
            orderInformation = new { amountDetails = new { totalAmount = OutboundHttp.FormatAmount(amount), currency = payment.Currency } }
        };

        GatewayCall call = await SendAsync(payment.Account, $"/pts/v2/payments/{payment.GatewayPaymentId}/refunds", body);
        refund.Error = call.Error;
        refund.GatewayId = call.Answer?["id"]?.ToString();
        if (call.Outcome != CallOutcome.Unknown)
        {
            refund.RecordStatus(RefundStatus(call), call.Content);
        }

        return await db.TrySaveAsync() ? refund.ToResponse() : refund.ToConflictResponse();
    }

    // ==================== Amounts and lookups ====================

    private decimal SurchargeFor(decimal fare)
    {
        decimal surchargePercent = configuration.GetValue("Cybersource:SurchargePercent", DefaultSurchargePercent);
        return Math.Round(fare * surchargePercent / 100m, 2, MidpointRounding.AwayFromZero);
    }

    private Task<Transaction?> FindPaymentAsync(string userId, Guid transactionId)
    {
        return db.Transactions.Include(t => t.Account).FirstOrDefaultAsync(t => t.Id == transactionId
            && t.Operation == TransactionOperation.Debit && t.Account.UserId == userId && t.Account.GatewayCode == GatewayCodes.Cybersource);
    }

    private Task<decimal> AmountRefundedOrInProgressAsync(Transaction payment)
    {
        return db.Transactions
            .Where(t => t.ParentId == payment.Id && t.Operation == TransactionOperation.Refund
                && (t.Status == TransactionStatus.Pending || t.Status == TransactionStatus.Succeeded))
            .SumAsync(t => t.Amount ?? 0);
    }

    private void UpdatePaymentRowSoAParallelRefundFailsItsVersionCheck(Transaction payment)
    {
        db.Entry(payment).Property(p => p.Status).IsModified = true;
    }

    // ==================== Fake gateway calls ====================

    private Task<GatewayCall> SendAsync(GatewayAccount account, string path, object body)
    {
        string fakeId = Guid.NewGuid().ToString("N");
        object answer = path switch
        {
            "/ipl/v2/payment-links" => new
            {
                id = fakeId,
                status = "ACTIVE",
                purchaseInformation = new { paymentLink = $"https://payment-link.invalid/{fakeId}" }
            },
            "/tss/v2/searches" => new
            {
                _embedded = new { transactionSummaries = new[] { new { id = fakeId, status = "AUTHORIZED" } } }
            },
            _ => new { id = fakeId, status = "PENDING" }
        };

        logger.LogInformation("Fake Cybersource answer for POST {Path} on account {AccountId}.", path, account.Id);
        return Task.FromResult(GatewayCall.FakeAnswer(answer));
    }

    // ==================== Reading a gateway answer ====================

    private static string? ActivePaymentLink(JsonNode? answer)
    {
        string? paymentLink = answer?["purchaseInformation"]?["paymentLink"]?.ToString();
        return answer?["status"]?.ToString() == "ACTIVE" && !string.IsNullOrEmpty(paymentLink) ? paymentLink : null;
    }

    private static TransactionStatus RefundStatus(GatewayCall call)
    {
        if (call.Outcome == CallOutcome.Rejected)
        {
            return TransactionStatus.Failed;
        }

        bool gatewayDeclined = call.Answer?["status"]?.ToString()?.Contains("DECLINE", StringComparison.OrdinalIgnoreCase) == true;
        return gatewayDeclined ? TransactionStatus.Declined : TransactionStatus.Succeeded;
    }

    private static IEnumerable<JsonNode> TransactionSummaries(JsonNode? searchAnswer)
    {
        return searchAnswer?["_embedded"]?["transactionSummaries"]?.AsArray().OfType<JsonNode>() ?? [];
    }

    private static bool IsRefund(JsonNode summary)
    {
        return ServiceNames(summary).Any(name => RefundServiceNameParts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase)));
    }

    private static IEnumerable<string> ServiceNames(JsonNode summary)
    {
        return summary["applicationInformation"]?["applications"]?.AsArray().Select(app => app?["name"]?.ToString() ?? string.Empty) ?? [];
    }

    private static TransactionStatus? StatusFromSummary(JsonNode summary)
    {
        string? status = summary["status"]?.ToString() ?? summary["applicationInformation"]?["status"]?.ToString();
        if (string.IsNullOrEmpty(status))
        {
            string? reasonCode = summary["applicationInformation"]?["reasonCode"]?.ToString();
            if (!string.IsNullOrEmpty(reasonCode))
            {
                return StatusFromReasonCode(reasonCode, summary);
            }

            status = summary["processorInformation"]?["eventStatus"]?.ToString();
        }

        return status?.ToUpperInvariant() switch
        {
            "AUTHORIZED" => TransactionStatus.Succeeded,
            "PENDING_AUTHENTICATION" => TransactionStatus.RedirectRequired,
            "DECLINED" or "DECLINE" => TransactionStatus.Declined,
            "ERROR" => TransactionStatus.Failed,
            _ => null
        };
    }

    private static TransactionStatus StatusFromReasonCode(string reasonCode, JsonNode summary)
    {
        return reasonCode switch
        {
            ReasonPayerMustComplete3DSecure => TransactionStatus.RedirectRequired,
            ReasonAcceptedPaymentIfAuthorizationRan => ServiceNames(summary).Contains("ics_auth")
                ? TransactionStatus.Succeeded
                : TransactionStatus.RedirectRequired,
            ReasonGatewaySystemError or ReasonGatewayTimeout => TransactionStatus.Failed,
            _ => TransactionStatus.Declined
        };
    }
}
