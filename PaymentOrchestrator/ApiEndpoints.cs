using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PaymentOrchestrator.Contracts;
using PaymentOrchestrator.Database;
using PaymentOrchestrator.Services;
using PaymentOrchestrator.Services.AllSecure;
using PaymentOrchestrator.Services.Cybersource;
using System.Security.Claims;

namespace PaymentOrchestrator;

public static class ApiEndpoints
{
    // ==================== Settings ====================

    public const string CallbackRateLimitPolicy = "CallbackRateLimit";
    private const string AllSecureCallbackRouteName = "AllSecureCallback";

    // ==================== Route map and login ====================

    public static void MapApiEndpoints(this WebApplication app)
    {
        app.MapMethods("/api/cybersource/health", [HttpMethods.Get, HttpMethods.Post], () => Results.Ok()).WithTags("Cybersource")
            .WithSummary("Check that the Cybersource routes answer")
            .WithDescription(
                "Returns 200 with an empty body. " +
                "It needs no login. " +
                "Cybersource can call it to confirm that this service is reachable.");
        app.MapPost("/api/allsecure/callback", (HttpRequest request, AllSecureGateway gateway, CancellationToken cancellationToken) =>
                gateway.HandleCallbackAsync(request, cancellationToken))
            .WithName(AllSecureCallbackRouteName).RequireRateLimiting(CallbackRateLimitPolicy).WithTags("AllSecure")
            .WithSummary("Receive a result from AllSecure")
            .WithDescription(
                "AllSecure calls this route when a card registration, a debit or another transaction gets its final result. " +
                "The service checks the signature of the message, and then it updates the transaction and the saved card. " +
                "It needs no login, because the signature proves the sender. " +
                "A wrong signature returns 401. " +
                "The route is rate limited for each client address.");
        app.MapPost("/api/identity/login", LogInAsync).WithTags("Identity")
            .WithSummary("Log in")
            .WithDescription(
                "Send a user name and a password. " +
                "A correct pair returns an access token and a refresh token. " +
                "Send the access token as a Bearer token with each later request. " +
                "A wrong pair returns 401. " +
                "After too many wrong attempts, the account locks for some minutes.");

        RouteGroupBuilder api = app.MapGroup("/api").RequireAuthorization(
            new AuthorizationPolicyBuilder(IdentityConstants.BearerScheme, BackendKeyHandler.SchemeName).RequireAuthenticatedUser().Build());
        api.MapGet("/me", (ClaimsPrincipal user) => new MeResponse(user.Identity!.Name!, [.. user.FindAll(ClaimTypes.Role).Select(c => c.Value)]))
            .WithTags("Identity")
            .WithSummary("Show who is logged in")
            .WithDescription(
                "Returns the user name and the roles of the caller. " +
                "Use it to check that a token or an API key works.");
        MapLedger(api.MapGroup("").WithTags("Ledger"));
        MapAdmin(api.MapGroup("/admin").RequireAuthorization(policy => policy.RequireRole(Roles.Admin)).WithTags("Admin"));
        MapCybersource(api.MapGroup("/cybersource").WithTags("Cybersource"));
        MapAllSecure(api.MapGroup("/allsecure").WithTags("AllSecure"));
    }

    private static async Task<IResult> LogInAsync(LoginRequest login, SignInManager<IdentityUser> signInManager)
    {
        signInManager.AuthenticationScheme = IdentityConstants.BearerScheme;
        Microsoft.AspNetCore.Identity.SignInResult result = await signInManager.PasswordSignInAsync(
            login.UserName, login.Password, isPersistent: false, lockoutOnFailure: true);
        return result.Succeeded ? Results.Empty : Results.Unauthorized();
    }

    // ==================== Admin routes ====================

    private static void MapAdmin(RouteGroupBuilder admin)
    {
        admin.MapGet("/users", (AppDbContext db, CancellationToken cancellationToken) =>
            db.Users
                .OrderBy(u => u.UserName)
                .Select(u => new UserResponse(
                    u.Id,
                    u.UserName,
                    (from userRole in db.UserRoles
                     join role in db.Roles on userRole.RoleId equals role.Id
                     where userRole.UserId == u.Id
                     select role.Name).ToList()))
                .ToListAsync(cancellationToken))
            .WithSummary("List all users")
            .WithDescription(
                "Returns each user with the user ID, the user name and the roles, in the order of the user names. " +
                "Only an administrator can call it.");

        admin.MapPost("/users", async (CreateUserRequest request, UserManager<IdentityUser> users, AppDbContext db) =>
        {
            await using IDbContextTransaction userAndRoleTogether = await db.Database.BeginTransactionAsync();
            IdentityUser user = new(request.UserName);
            IdentityResult result = await users.CreateAsync(user, request.Password);
            if (result.Succeeded)
            {
                result = await users.AddToRoleAsync(user, request.Role);
            }

            if (!result.Succeeded)
            {
                return Results.Problem(string.Join(" ", result.Errors.Select(e => e.Description)), statusCode: StatusCodes.Status400BadRequest);
            }

            await userAndRoleTogether.CommitAsync();
            return Results.Ok(new UserResponse(user.Id, user.UserName, [request.Role]));
        })
            .WithSummary("Create a user")
            .WithDescription(
                "Creates a user with a user name, a password and one role: User or Admin. " +
                "Returns the new user. " +
                "A user name that exists, or a password that is too weak, returns 400 with the reason. " +
                "Only an administrator can call it.");

        admin.MapGet("/gateway-accounts", (AppDbContext db, CancellationToken cancellationToken) =>
            db.GatewayAccounts
                .Select(a => new GatewayAccountResponse(a.Id, a.UserId, a.GatewayCode, a.Sandbox))
                .ToListAsync(cancellationToken))
            .WithSummary("List the gateway accounts of all users")
            .WithDescription(
                "Returns each gateway account with its ID, its owner, its gateway and its mode: sandbox or production. " +
                "It never returns the credentials. " +
                "Only an administrator can call it.");

        admin.MapPut("/gateway-accounts/cybersource", (SaveCybersourceAccountRequest request, AppDbContext db, IDataProtectionProvider protection) =>
            GatewayAccounts.SaveAsync(db, protection, GatewayCodes.Cybersource, request.UserId, request.Sandbox, request.Credentials))
            .WithSummary("Save the Cybersource account of a user")
            .WithDescription(
                "Stores the Cybersource merchant ID, key ID and secret key for one user and one mode: sandbox or production. " +
                "If that user already has an account for that mode, the new credentials replace the old credentials. " +
                "The service stores the credentials encrypted. " +
                "Only an administrator can call it.");

        admin.MapPut("/gateway-accounts/allsecure", (SaveAllSecureAccountRequest request, AppDbContext db, IDataProtectionProvider protection) =>
            GatewayAccounts.SaveAsync(db, protection, GatewayCodes.AllSecure, request.UserId, request.Sandbox, request.Credentials))
            .WithSummary("Save the AllSecure account of a user")
            .WithDescription(
                "Stores the AllSecure API key, API user, API password and shared secret for one user and one mode: sandbox or production. " +
                "If that user already has an account for that mode, the new credentials replace the old credentials. " +
                "The service stores the credentials encrypted. " +
                "Only an administrator can call it.");

        admin.MapGet("/monitoring", (IHttpClientFactory clients, CancellationToken cancellationToken) =>
            Monitoring.ReadAsync(clients.CreateClient(Monitoring.Client), cancellationToken))
            .WithSummary("Show the monitoring status")
            .WithDescription(
                "Reads Prometheus and returns each scrape target with its health, and the firing and pending alerts. " +
                "A blackbox target also shows the result of its probe. " +
                "If Prometheus is not configured or does not answer, the answer is still 200, with available set to false and the reason. " +
                "Only an administrator can call it.");
    }

    // ==================== Ledger routes ====================

    private static void MapLedger(RouteGroupBuilder ledger)
    {
        ledger.MapGet("/gateway-accounts", (ClaimsPrincipal user, AppDbContext db, CancellationToken cancellationToken) =>
            db.GatewayAccounts
                .Where(a => a.UserId == UserId(user))
                .Select(a => new GatewayAccountResponse(a.Id, a.UserId, a.GatewayCode, a.Sandbox))
                .ToListAsync(cancellationToken))
            .WithSummary("List my gateway accounts")
            .WithDescription(
                "Returns the gateway accounts of the caller. " +
                "Each payment request needs the ID of one of these accounts. " +
                "It never returns the credentials.");

        ledger.MapGet("/transactions", (ClaimsPrincipal user, AppDbContext db, CancellationToken cancellationToken) =>
            db.Transactions
                .Where(t => t.Account.UserId == UserId(user))
                .OrderByDescending(t => t.CreatedAt)
                .Select(t => new TransactionResponse(
                    t.Id, t.ParentId, t.Account.GatewayCode, t.Operation, t.Status, t.Amount, t.Currency,
                    t.MerchantReference, t.RedirectUrl, t.Error, t.CreatedAt))
                .ToListAsync(cancellationToken))
            .WithSummary("List my transactions")
            .WithDescription(
                "Returns all transactions of the caller, with the newest first: payments, refunds, card registrations, voids and card removals. " +
                "Each row shows the status, the amount, the merchant reference and the last error. " +
                "A refund points to its payment through the parent ID.");

        ledger.MapGet("/gateway-docs", (IHttpClientFactory clients, CancellationToken cancellationToken) =>
            Task.WhenAll(GatewayDocs.Pages.Select(page => GatewayDocs.CheckAsync(clients.CreateClient(GatewayDocs.Client), page, cancellationToken))))
            .WithSummary("Check the documentation of the gateways")
            .WithDescription(
                "Sends one request from this service to the API documentation of each gateway. " +
                "Each row shows the address, whether it answered with success, the HTTP status, the time in milliseconds and the error. " +
                "It shows that the service can reach the internet. " +
                "It uses no gateway account.");
    }

    // ==================== Cybersource routes ====================

    private static void MapCybersource(RouteGroupBuilder cybersource)
    {
        cybersource.MapPost("/payment-links", async (ClaimsPrincipal user, CreatePaymentLinkRequest request, CybersourceGateway gateway) =>
            OkOrNotFound(await gateway.CreatePaymentLinkAsync(UserId(user), request)))
            .WithSummary("Create a payment link")
            .WithDescription(
                "Creates a Cybersource payment page for one fare, and returns its address in the redirect URL. " +
                "Send that address to the payer, who pays there with a card. " +
                "The amount is the fare plus the configured surcharge. " +
                "The status stays RedirectRequired until the payer pays, so refresh the status later. " +
                "An unknown gateway account returns 404.");

        cybersource.MapPost("/transactions/{transactionId:guid}/status", async (ClaimsPrincipal user, Guid transactionId, CybersourceGateway gateway) =>
            OkOrNotFound(await gateway.RefreshStatusAsync(UserId(user), transactionId)))
            .WithSummary("Refresh the status of a payment link")
            .WithDescription(
                "Asks Cybersource if the payer paid, and stores the answer. " +
                "Returns the transaction with its current status. " +
                "If Cybersource does not answer, the status stays the same and the error message gives the reason. " +
                "An unknown transaction returns 404.");

        cybersource.MapPost("/transactions/{transactionId:guid}/refunds",
            async (ClaimsPrincipal user, Guid transactionId, RefundRequest request, CybersourceGateway gateway) =>
            OkOrNotFound(await gateway.RefundAsync(UserId(user), transactionId, request)))
            .WithSummary("Refund a payment")
            .WithDescription(
                "Returns money to the payer of a succeeded payment. " +
                "Send an amount for a partial refund, or send no amount to refund all that remains. " +
                "The total of all refunds cannot be more than the payment. " +
                "The answer is the new refund transaction. " +
                "An unknown transaction returns 404.");
    }

    // ==================== AllSecure routes ====================

    private static void MapAllSecure(RouteGroupBuilder allSecure)
    {
        allSecure.MapPost("/cards", async (ClaimsPrincipal user, HttpContext http, RegisterAllSecureCardRequest request, AllSecureGateway gateway) =>
            OkOrNotFound(await gateway.RegisterCardAsync(UserId(user), request, CallbackUrl(http))))
            .WithSummary("Save a card for later payments")
            .WithDescription(
                "Registers the card of a customer with AllSecure. " +
                "AllSecure reserves the given amount to validate the card. " +
                "The answer has the card ID. " +
                "If the status is RedirectRequired, send the payer to the redirect URL to confirm the card. " +
                "The card is ready when its status is Active. " +
                "An unknown gateway account returns 404.");

        allSecure.MapGet("/cards", (ClaimsPrincipal user, string customerReference, AllSecureGateway gateway, CancellationToken cancellationToken) =>
            gateway.ListCardsAsync(UserId(user), customerReference, cancellationToken))
            .WithSummary("List the saved cards of a customer")
            .WithDescription(
                "Returns the cards that one customer saved, with the newest first. " +
                "Each card shows its status, its brand, its last 4 digits and its expiry date. " +
                "The service never stores the full card number.");

        allSecure.MapDelete("/cards/{cardId:guid}", async (ClaimsPrincipal user, Guid cardId, AllSecureGateway gateway) =>
            OkOrNotFound(await gateway.DeregisterAsync(UserId(user), cardId)))
            .WithSummary("Remove a saved card")
            .WithDescription(
                "Tells AllSecure to delete the saved card, so no later payment can use it. " +
                "Only an active card can be removed. " +
                "An unknown card returns 404.");

        allSecure.MapPost("/cards/{cardId:guid}/debits",
            async (ClaimsPrincipal user, HttpContext http, Guid cardId, DebitSavedCardRequest request, AllSecureGateway gateway) =>
            OkOrNotFound(await gateway.DebitAsync(UserId(user), cardId, request, CallbackUrl(http))))
            .WithSummary("Charge a saved card")
            .WithDescription(
                "Takes an amount from a saved card. " +
                "The payer does not need to be present. " +
                "The card must be active. " +
                "The service refuses a second charge with the same merchant reference while the first charge is open or succeeded. " +
                "This prevents a double charge. " +
                "An unknown card returns 404.");

        allSecure.MapPost("/transactions/{transactionId:guid}/status", async (ClaimsPrincipal user, Guid transactionId, AllSecureGateway gateway) =>
            OkOrNotFound(await gateway.RefreshStatusAsync(UserId(user), transactionId)))
            .WithSummary("Refresh the status of an AllSecure transaction")
            .WithDescription(
                "Asks AllSecure for the current result of a transaction, and stores the answer. " +
                "Use it when the result from AllSecure did not arrive. " +
                "If AllSecure gives no final result, the status stays the same. " +
                "An unknown transaction returns 404.");
    }

    // ==================== Helpers ====================

    private static string CallbackUrl(HttpContext http)
    {
        string? overrideForHostTheGatewayCannotReach = http.RequestServices.GetRequiredService<IConfiguration>()["AllSecure:CallbackUrl"];
        if (!string.IsNullOrEmpty(overrideForHostTheGatewayCannotReach))
        {
            return overrideForHostTheGatewayCannotReach;
        }

        return http.RequestServices.GetRequiredService<LinkGenerator>().GetUriByName(http, AllSecureCallbackRouteName, values: null)!;
    }

    private static string UserId(ClaimsPrincipal user)
    {
        return user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    }

    private static IResult OkOrNotFound(GatewayTransactionResponse? response)
    {
        return response is null ? Results.NotFound() : Results.Ok(response);
    }
}
