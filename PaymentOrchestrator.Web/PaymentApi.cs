using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Components.Authorization;
using PaymentOrchestrator.Contracts;
using System.Net;
using System.Net.Http.Headers;

namespace PaymentOrchestrator.Web;

public sealed class PaymentApi(HttpClient httpClient, AuthenticationStateProvider authentication)
{
    public const string AccessTokenClaim = "access_token";

    // ==================== Login and identity ====================

    public async Task<AccessTokenResponse?> LogInAsync(string userName, string password)
    {
        using HttpResponseMessage response = await httpClient.PostAsJsonAsync("api/identity/login", new LoginRequest(userName, password));
        bool wrongOrMissingCredentials = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest;
        if (wrongOrMissingCredentials)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
    }

    public Task<MeResponse> GetMeAsync(string accessToken)
    {
        return SendAsync<MeResponse>(HttpMethod.Get, "api/me", null, accessToken);
    }

    // ==================== Admin ====================

    public Task<List<UserResponse>> GetUsersAsync()
    {
        return SendAsync<List<UserResponse>>(HttpMethod.Get, "api/admin/users", null);
    }

    public Task<UserResponse> CreateUserAsync(CreateUserRequest request)
    {
        return SendAsync<UserResponse>(HttpMethod.Post, "api/admin/users", request);
    }

    public Task<List<GatewayAccountResponse>> GetAllGatewayAccountsAsync()
    {
        return SendAsync<List<GatewayAccountResponse>>(HttpMethod.Get, "api/admin/gateway-accounts", null);
    }

    public Task<GatewayAccountResponse> SaveCybersourceAccountAsync(SaveCybersourceAccountRequest request)
    {
        return SendAsync<GatewayAccountResponse>(HttpMethod.Put, "api/admin/gateway-accounts/cybersource", request);
    }

    public Task<GatewayAccountResponse> SaveAllSecureAccountAsync(SaveAllSecureAccountRequest request)
    {
        return SendAsync<GatewayAccountResponse>(HttpMethod.Put, "api/admin/gateway-accounts/allsecure", request);
    }

    public Task<MonitoringResponse> GetMonitoringAsync()
    {
        return SendAsync<MonitoringResponse>(HttpMethod.Get, "api/admin/monitoring", null);
    }

    // ==================== My gateway accounts and transactions ====================

    public Task<List<GatewayAccountResponse>> GetGatewayAccountsAsync()
    {
        return SendAsync<List<GatewayAccountResponse>>(HttpMethod.Get, "api/gateway-accounts", null);
    }

    public Task<List<TransactionResponse>> GetTransactionsAsync()
    {
        return SendAsync<List<TransactionResponse>>(HttpMethod.Get, "api/transactions", null);
    }

    public Task<List<GatewayDocsResponse>> CheckGatewayDocsAsync()
    {
        return SendAsync<List<GatewayDocsResponse>>(HttpMethod.Get, "api/gateway-docs", null);
    }

    // ==================== Cybersource ====================

    public Task<GatewayTransactionResponse> CreatePaymentLinkAsync(CreatePaymentLinkRequest request)
    {
        return SendAsync<GatewayTransactionResponse>(HttpMethod.Post, "api/cybersource/payment-links", request);
    }

    public Task<GatewayTransactionResponse> RefreshCybersourceStatusAsync(Guid transactionId)
    {
        return SendAsync<GatewayTransactionResponse>(HttpMethod.Post, $"api/cybersource/transactions/{transactionId}/status", null);
    }

    public Task<GatewayTransactionResponse> RefundRemainingAmountAsync(Guid transactionId)
    {
        return SendAsync<GatewayTransactionResponse>(HttpMethod.Post, $"api/cybersource/transactions/{transactionId}/refunds", new RefundRequest(null));
    }

    // ==================== Helpers ====================

    public static string DisplayAmount(TransactionResponse transaction)
    {
        return $"{transaction.Amount?.ToString("N2")} {transaction.Currency}";
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, string? accessToken = null)
    {
        accessToken ??= (await authentication.GetAuthenticationStateAsync()).User.FindFirst(AccessTokenClaim)?.Value;
        using HttpRequestMessage request = new(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body),
            Headers = { Authorization = new AuthenticationHeaderValue("Bearer", accessToken) }
        };

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new UnauthorizedAccessException("Your session ended. Log in again.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(await ReadErrorMessageAsync(response));
        }

        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<string> ReadErrorMessageAsync(HttpResponseMessage response)
    {
        string fallback = $"The payment service answered with status {(int)response.StatusCode}.";
        if (response.Content.Headers.ContentType?.MediaType != "application/problem+json")
        {
            return fallback;
        }

        HttpValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();
        if (!string.IsNullOrEmpty(problem?.Detail))
        {
            return problem.Detail;
        }

        IEnumerable<string> validationErrors = problem?.Errors.SelectMany(error => error.Value) ?? [];
        return validationErrors.Any() ? string.Join(" ", validationErrors) : fallback;
    }
}
