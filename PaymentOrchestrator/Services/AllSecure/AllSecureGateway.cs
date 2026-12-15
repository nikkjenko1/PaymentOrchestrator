using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PaymentOrchestrator.Contracts;
using PaymentOrchestrator.Database;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PaymentOrchestrator.Services.AllSecure;

public sealed class AllSecureGateway(
    AppDbContext db,
    IDataProtectionProvider protection,
    ILogger<AllSecureGateway> logger)
{
    // ==================== Settings ====================

    private const string CustomerPurpose = "SavedCard.Customer";
    private const int VoidBatchSize = 20;
    private static readonly TimeSpan VoidWaitBeforeSending = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan VoidGiveUpAfter = TimeSpan.FromDays(1);
    private static readonly IResult AcknowledgeToStopRedelivery = Results.Text("OK");

    // ==================== Cards: register, list, charge, remove ====================

    public async Task<GatewayTransactionResponse?> RegisterCardAsync(string userId, RegisterAllSecureCardRequest request, string callbackUrl)
    {
        GatewayAccount? account = await db.GatewayAccounts.FirstOrDefaultAsync(
            a => a.Id == request.GatewayAccountId && a.UserId == userId && a.GatewayCode == GatewayCodes.AllSecure);
        if (account is null)
        {
            return null;
        }

        AllSecureCustomer customerToStore = request.Customer with { Identification = null };
        AllSecureCustomer customerForGateway = request.Customer with { Identification = request.CustomerReference };

        Transaction registration = Transaction.Start(account, TransactionOperation.Register, amount: request.Amount, currency: request.Currency);
        SavedCard card = new()
        {
            Account = account,
            RegistrationTransactionId = registration.Id,
            CustomerReference = request.CustomerReference,
            Status = SavedCardStatus.Pending,
            ProtectedCustomer = protection.ProtectJson(CustomerPurpose, customerToStore)
        };
        db.Transactions.Add(registration);
        db.SavedCards.Add(card);
        await db.SaveChangesAsync();

        var body = new
        {
            merchantTransactionId = registration.IdSentToGateway,
            amount = OutboundHttp.FormatAmount(request.Amount),
            currency = request.Currency,
            transactionToken = request.TransactionToken,
            withRegister = true,
            transactionIndicator = "SINGLE",
            callbackUrl,
            description = "Card validation and registration",
            language = request.Language,
            customer = customerForGateway
        };

        GatewayCall call = await SendAsync(account, HttpMethod.Post, "transaction", "preauthorize", body);
        return await ApplyAnswerAsync(registration, call, card.Id);
    }

    public Task<List<SavedCardResponse>> ListCardsAsync(string userId, string customerReference, CancellationToken cancellationToken)
    {
        return db.SavedCards
            .Where(c => c.Account.UserId == userId && c.CustomerReference == customerReference)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new SavedCardResponse(
                c.Id, c.GatewayAccountId, c.CustomerReference, c.Status, c.Brand, c.Last4, c.ExpiryMonth, c.ExpiryYear, c.CardHolder, c.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<GatewayTransactionResponse?> DebitAsync(string userId, Guid cardId, DebitSavedCardRequest request, string callbackUrl)
    {
        if (await FindCardAsync(userId, cardId) is not { } card)
        {
            return null;
        }

        if (card.Status != SavedCardStatus.Active)
        {
            return GatewayTransactionResponse.RejectedBeforeGateway("The card is not active.", card.Id);
        }

        Transaction debit = Transaction.Start(
            card.Account, TransactionOperation.Debit, card.RegistrationTransactionId, request.MerchantReference, request.Amount, request.Currency);
        db.Transactions.Add(debit);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return GatewayTransactionResponse.RejectedBeforeGateway(
                "A debit for this merchant reference is pending, waits for the payer, or succeeded. Refresh its status instead.", card.Id);
        }

        var body = new
        {
            merchantTransactionId = debit.IdSentToGateway,
            amount = OutboundHttp.FormatAmount(request.Amount),
            currency = request.Currency,
            referenceUuid = card.GatewayToken,
            callbackUrl,
            withRegister = false,
            transactionIndicator = "CARDONFILE-MERCHANT-INITIATED",
            customer = protection.UnprotectJson<AllSecureCustomer>(CustomerPurpose, card.ProtectedCustomer)
        };

        GatewayCall call = await SendAsync(card.Account, HttpMethod.Post, "transaction", "debit", body);
        return await ApplyAnswerAsync(debit, call, card.Id);
    }

    public async Task<GatewayTransactionResponse?> DeregisterAsync(string userId, Guid cardId)
    {
        if (await FindCardAsync(userId, cardId) is not { } card)
        {
            return null;
        }

        if (card.Status != SavedCardStatus.Active)
        {
            return GatewayTransactionResponse.RejectedBeforeGateway("The card is not active.", card.Id);
        }

        Transaction deregistration = Transaction.Start(card.Account, TransactionOperation.Deregister, card.RegistrationTransactionId);
        db.Transactions.Add(deregistration);
        await db.SaveChangesAsync();

        var body = new { merchantTransactionId = deregistration.IdSentToGateway, referenceUuid = card.GatewayToken };
        GatewayCall call = await SendAsync(card.Account, HttpMethod.Post, "transaction", "deregister", body);
        return await ApplyAnswerAsync(deregistration, call, card.Id);
    }

    // ==================== Status refresh and pending voids ====================

    public async Task<GatewayTransactionResponse?> RefreshStatusAsync(string userId, Guid transactionId)
    {
        Transaction? transaction = await db.Transactions.Include(t => t.Account).FirstOrDefaultAsync(
            t => t.Id == transactionId && t.Account.UserId == userId && t.Account.GatewayCode == GatewayCodes.AllSecure);
        if (transaction is null)
        {
            return null;
        }

        GatewayCall call = await SendStatusRequestAsync(transaction);
        if (AllSecureOutcome.FromStatus(call.Answer) is not { } status)
        {
            return transaction.ToResponse() with { ErrorMessage = call.Error ?? transaction.Error };
        }

        return await ApplyOutcomeAsync(transaction, status, call.Answer!, call.Content) ? transaction.ToResponse() : transaction.ToConflictResponse();
    }

    public async Task SendPendingVoidsAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<Transaction> pendingVoids = await db.Transactions
            .Include(t => t.Account)
            .Include(t => t.Parent)
            .Where(t => t.Operation == TransactionOperation.Void && t.Status == TransactionStatus.Pending
                && t.CreatedAt < now - VoidWaitBeforeSending && t.CreatedAt > now - VoidGiveUpAfter
                && t.Account.GatewayCode == GatewayCodes.AllSecure)
            .OrderBy(t => t.CreatedAt)
            .Take(VoidBatchSize)
            .ToListAsync(cancellationToken);

        foreach (Transaction voidTransaction in pendingVoids)
        {
            GatewayCall statusCall = await SendStatusRequestAsync(voidTransaction);
            if (AllSecureOutcome.FromStatus(statusCall.Answer) is { } status)
            {
                if (!await ApplyOutcomeAsync(voidTransaction, status, statusCall.Answer!, statusCall.Content))
                {
                    return;
                }
            }
            else if (AllSecureOutcome.GatewayDoesNotKnowTransaction(statusCall.Answer))
            {
                var body = new { merchantTransactionId = voidTransaction.IdSentToGateway, referenceUuid = voidTransaction.Parent!.GatewayId };
                GatewayCall voidCall = await SendAsync(voidTransaction.Account, HttpMethod.Post, "transaction", "void", body);
                await ApplyAnswerAsync(voidTransaction, voidCall, null);
            }
        }
    }

    // ==================== The callback from AllSecure ====================

    public async Task<IResult> HandleCallbackAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        byte[] body = await ReadBodyAsync(request, cancellationToken);
        JsonNode? parsedBody;
        try
        {
            parsedBody = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (parsedBody is not JsonObject callback || await FindCallbackTransactionAsync(callback, cancellationToken) is not { } transaction)
        {
            logger.LogWarning("AllSecure callback for an unknown merchantTransactionId.");
            return AcknowledgeToStopRedelivery;
        }

        if (!HasValidSignature(request, body, transaction.Account))
        {
            logger.LogWarning("AllSecure callback for transaction {TransactionId} has an invalid signature.", transaction.Id);
            return Results.Unauthorized();
        }

        if (AllSecureOutcome.FromCallback(callback) is not { } status)
        {
            return AcknowledgeToStopRedelivery;
        }

        bool saved = await ApplyOutcomeAsync(transaction, status, callback, Encoding.UTF8.GetString(body));
        return saved ? AcknowledgeToStopRedelivery : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    // ==================== Applying an answer to the transaction and the card ====================

    private async Task<GatewayTransactionResponse> ApplyAnswerAsync(Transaction transaction, GatewayCall call, Guid? cardId)
    {
        bool saved;
        if (AllSecureOutcome.FromTransaction(call.Answer) is { } status)
        {
            saved = await ApplyOutcomeAsync(transaction, status, call.Answer!, call.Content);
        }
        else
        {
            transaction.Error = call.Error;
            saved = await db.TrySaveAsync();
        }

        return saved ? transaction.ToResponse(cardId) : transaction.ToConflictResponse(cardId);
    }

    private async Task<bool> ApplyOutcomeAsync(Transaction transaction, TransactionStatus status, JsonNode answer, string content)
    {
        transaction.GatewayId ??= answer["uuid"]?.ToString();
        transaction.GatewayPaymentId ??= answer["purchaseId"]?.ToString();
        if (status != transaction.Status)
        {
            if (status == TransactionStatus.RedirectRequired)
            {
                transaction.RedirectUrl = answer["redirectUrl"]?.ToString();
            }

            transaction.Error = status == TransactionStatus.Declined ? AllSecureOutcome.ErrorOf(answer) : null;
            transaction.RecordStatus(status, content);
            await UpdateSavedCardAsync(transaction, status, answer);
        }

        return await db.TrySaveAsync();
    }

    private async Task UpdateSavedCardAsync(Transaction transaction, TransactionStatus status, JsonNode answer)
    {
        if (transaction.Operation is not (TransactionOperation.Register or TransactionOperation.Deregister))
        {
            return;
        }

        Guid registrationId = transaction.ParentId ?? transaction.Id;
        SavedCard? card = await db.SavedCards.FirstOrDefaultAsync(c => c.RegistrationTransactionId == registrationId);
        if (card is null)
        {
            return;
        }

        bool isRegistration = transaction.Operation == TransactionOperation.Register;
        bool cardCheckPassed = isRegistration && status == TransactionStatus.Succeeded && (card.Status is SavedCardStatus.Pending or SavedCardStatus.Failed);
        bool cardCheckDeclined = isRegistration && status == TransactionStatus.Declined && card.Status == SavedCardStatus.Pending;
        bool deregistrationSucceeded = !isRegistration && status == TransactionStatus.Succeeded;

        if (cardCheckPassed)
        {
            Activate(card, transaction, answer);
            db.Transactions.Add(Transaction.Start(transaction.Account, TransactionOperation.Void, transaction.Id));
        }
        else if (cardCheckDeclined)
        {
            card.Status = SavedCardStatus.Failed;
        }
        else if (deregistrationSucceeded)
        {
            card.Status = SavedCardStatus.Deregistered;
        }
    }

    private void Activate(SavedCard card, Transaction registration, JsonNode answer)
    {
        JsonNode? cardData = answer["returnData"];
        string? Field(string name)
        {
            return cardData?[name]?.ToString();
        }

        AllSecureCustomer customer = protection.UnprotectJson<AllSecureCustomer>(CustomerPurpose, card.ProtectedCustomer);
        string customerName = $"{customer.FirstName} {customer.LastName}".Trim();

        card.Status = SavedCardStatus.Active;
        card.GatewayToken = registration.GatewayId;
        card.Brand = (Field("binBrand") ?? Field("type"))?.ToUpperInvariant();
        card.Last4 = Field("lastFourDigits");
        card.ExpiryMonth = Field("expiryMonth");
        card.ExpiryYear = Field("expiryYear");
        card.CardHolder = string.IsNullOrEmpty(Field("cardHolder")) ? customerName : Field("cardHolder");
        card.ProtectedCustomer = protection.ProtectJson(CustomerPurpose,
            customer with { BillingCountry = AllSecureOutcome.BillingCountry(Field("binCountry"), card.Brand) });
    }

    // ==================== Lookups ====================

    private Task<SavedCard?> FindCardAsync(string userId, Guid cardId)
    {
        return db.SavedCards.Include(c => c.Account).FirstOrDefaultAsync(
            c => c.Id == cardId && c.Account.UserId == userId && c.Account.GatewayCode == GatewayCodes.AllSecure);
    }

    private async Task<Transaction?> FindCallbackTransactionAsync(JsonObject callback, CancellationToken cancellationToken)
    {
        if (!Transaction.TryParseIdSentToGateway(callback["merchantTransactionId"]?.ToString(), out Guid transactionId))
        {
            return null;
        }

        return await db.Transactions.Include(t => t.Account).FirstOrDefaultAsync(
            t => t.Id == transactionId && t.Account.GatewayCode == GatewayCodes.AllSecure, cancellationToken);
    }

    // ==================== Callback signature and body ====================

    private bool HasValidSignature(HttpRequest request, byte[] body, GatewayAccount account)
    {
        string? signature = request.Headers["X-Signature"].FirstOrDefault();
        string date = request.Headers["X-Date"].FirstOrDefault() ?? request.Headers.Date.ToString();
        string requestUri = $"{request.PathBase}{request.Path}{request.QueryString}";
        string sharedSecret = protection.ReadCredentials<AllSecureCredentials>(account).SharedSecret;
        return AllSecureSignature.IsValid(signature, request.Method, body, request.ContentType ?? string.Empty, date, requestUri, sharedSecret);
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using MemoryStream buffer = new();
        await request.Body.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    // ==================== Fake gateway calls ====================

    private Task<GatewayCall> SendStatusRequestAsync(Transaction transaction)
    {
        return SendAsync(transaction.Account, HttpMethod.Get, "status", $"getByMerchantTransactionId/{transaction.IdSentToGateway}", null);
    }

    private Task<GatewayCall> SendAsync(GatewayAccount account, HttpMethod method, string section, string operation, object? body)
    {
        object answer = section == "status"
            ? new { success = false }
            : new
            {
                success = true,
                uuid = Guid.NewGuid().ToString("N"),
                purchaseId = Guid.NewGuid().ToString("N"),
                returnType = "FINISHED",
                returnData = new { binBrand = "VISA", lastFourDigits = "1111", expiryMonth = "12", expiryYear = "2030", binCountry = "SI" }
            };

        logger.LogInformation("Fake AllSecure answer for {Method} {Section}/{Operation} on account {AccountId}.", method, section, operation, account.Id);
        return Task.FromResult(GatewayCall.FakeAnswer(answer));
    }
}
