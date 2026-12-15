using PaymentOrchestrator.Contracts;
using System.Diagnostics;

namespace PaymentOrchestrator.Services;

public sealed record GatewayDocsPage(string Gateway, string Title, Uri Url);

public static class GatewayDocs
{
    public const string Client = "GatewayDocs";

    public static readonly IReadOnlyList<GatewayDocsPage> Pages =
    [
        new(GatewayCodes.AllSecure, "Transaction API", new Uri("https://asxgw.com/documentation/api?xml")),
        new(GatewayCodes.Cybersource, "Create a payment link",
            new Uri("https://developer.cybersource.com/api-reference-assets/index.html#pay-by-link_payment-links_create-a-payment-link")),
    ];

    public static async Task<GatewayDocsResponse> CheckAsync(HttpClient client, GatewayDocsPage page, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using HttpResponseMessage response = await client.GetAsync(page.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return Result(page, response.IsSuccessStatusCode, (int)response.StatusCode, stopwatch, null);
        }
        catch (Exception exception) when (OutboundHttp.IsNetworkFailure(exception) && !cancellationToken.IsCancellationRequested)
        {
            return Result(page, false, null, stopwatch, exception.Message);
        }
    }

    private static GatewayDocsResponse Result(GatewayDocsPage page, bool reachable, int? statusCode, Stopwatch stopwatch, string? error)
    {
        return new GatewayDocsResponse(
            page.Gateway, page.Title, page.Url.AbsoluteUri, reachable, statusCode, stopwatch.ElapsedMilliseconds, error, DateTimeOffset.UtcNow);
    }
}
