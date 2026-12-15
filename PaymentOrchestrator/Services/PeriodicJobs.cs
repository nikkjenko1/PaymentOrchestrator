using Microsoft.EntityFrameworkCore;
using PaymentOrchestrator.Database;
using PaymentOrchestrator.Services.AllSecure;
using System.Globalization;
using System.Text.Json;

namespace PaymentOrchestrator.Services;

public sealed class PeriodicJobs(
    IServiceScopeFactory scopes, IConfiguration configuration, IHttpClientFactory httpClients, ILogger<PeriodicJobs> logger) : BackgroundService
{
    // ==================== Settings ====================

    public const string WebhookClient = "Webhooks";
    private const int WebhookBatchSize = 50;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WebhookGiveUpAfter = TimeSpan.FromDays(3);

    // ==================== The job loop ====================

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunAsync("webhook delivery", DeliverWebhooksAsync, stoppingToken);
            await RunAsync("AllSecure void sending", SendAllSecureVoidsAsync, stoppingToken);
        }
    }

    private async Task RunAsync(string job, Func<IServiceProvider, CancellationToken, Task> work, CancellationToken stoppingToken)
    {
        try
        {
            using IServiceScope scope = scopes.CreateScope();
            await work(scope.ServiceProvider, stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "The {Job} job failed.", job);
        }
    }

    // ==================== AllSecure voids ====================

    private static Task SendAllSecureVoidsAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        return services.GetRequiredService<AllSecureGateway>().SendPendingVoidsAsync(cancellationToken);
    }

    // ==================== Webhook delivery ====================

    private async Task DeliverWebhooksAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        string? url = configuration["Webhooks:Url"];
        string? secret = configuration["Webhooks:Secret"];
        bool webhooksConfigured = !string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(secret);
        if (!webhooksConfigured)
        {
            return;
        }

        AppDbContext db = services.GetRequiredService<AppDbContext>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<TransactionEvent> due = await db.TransactionEvents
            .Include(e => e.Transaction).ThenInclude(t => t.Account)
            .Where(e => e.WebhookDeliveredAt == null
                && e.OccurredAt > now - WebhookGiveUpAfter
                && (e.WebhookNextAttemptAt == null || e.WebhookNextAttemptAt <= now))
            .OrderBy(e => e.Id)
            .Take(WebhookBatchSize)
            .ToListAsync(cancellationToken);

        HttpClient client = httpClients.CreateClient(WebhookClient);
        foreach (TransactionEvent transactionEvent in due)
        {
            if (await TryPostAsync(client, url!, secret!, WebhookPayload(transactionEvent), cancellationToken))
            {
                transactionEvent.WebhookDeliveredAt = DateTimeOffset.UtcNow;
            }
            else
            {
                transactionEvent.WebhookAttempts++;
                transactionEvent.WebhookNextAttemptAt = DateTimeOffset.UtcNow + Webhooks.RetryDelay(transactionEvent.WebhookAttempts);
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private static byte[] WebhookPayload(TransactionEvent transactionEvent)
    {
        Transaction transaction = transactionEvent.Transaction;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventId = transactionEvent.Id,
            transactionId = transaction.Id,
            parentId = transaction.ParentId,
            gatewayCode = transaction.Account.GatewayCode,
            operation = transaction.Operation,
            status = transactionEvent.Status,
            amount = transaction.Amount,
            currency = transaction.Currency,
            merchantReference = transaction.MerchantReference,
            redirectUrl = transaction.RedirectUrl,
            error = transaction.Error,
            occurredAt = transactionEvent.OccurredAt
        }, JsonSerializerOptions.Web);
    }

    private static async Task<bool> TryPostAsync(HttpClient client, string url, string secret, byte[] body, CancellationToken cancellationToken)
    {
        string timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using HttpRequestMessage request = new(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(body) { Headers = { ContentType = new("application/json") } }
        };
        request.Headers.Add(Webhooks.TimestampHeader, timestamp);
        request.Headers.Add(Webhooks.SignatureHeader, Webhooks.Sign(secret, timestamp, body));

        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (OutboundHttp.IsNetworkFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
