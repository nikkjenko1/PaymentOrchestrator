using PaymentOrchestrator.Contracts;
using PaymentOrchestrator.Services;
using System.Net;

namespace PaymentOrchestrator.Tests;

public sealed class GatewayDocsTests
{
    private static readonly GatewayDocsPage Page = new(GatewayCodes.Cybersource, "Create a payment link", new Uri("https://docs.example/pay"));

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(answer(request));
        }
    }

    private static Task<GatewayDocsResponse> CheckAsync(FakeHandler handler)
    {
        return GatewayDocs.CheckAsync(new HttpClient(handler), Page, CancellationToken.None);
    }

    [Fact]
    public async Task The_check_sends_a_GET_request_to_the_docs_address()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        await CheckAsync(handler);

        Assert.Equal(HttpMethod.Get, handler.Request!.Method);
        Assert.Equal(Page.Url, handler.Request.RequestUri);
    }

    [Fact]
    public async Task A_success_answer_means_the_docs_are_reachable()
    {
        GatewayDocsResponse result = await CheckAsync(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));

        Assert.True(result.Reachable);
        Assert.Equal(200, result.StatusCode);
        Assert.Null(result.Error);
        Assert.Equal(GatewayCodes.Cybersource, result.Gateway);
        Assert.Equal("Create a payment link", result.Title);
        Assert.Equal("https://docs.example/pay", result.Url);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task An_error_answer_means_the_docs_are_not_reachable_and_keeps_the_status(HttpStatusCode status)
    {
        GatewayDocsResponse result = await CheckAsync(new FakeHandler(_ => new HttpResponseMessage(status)));

        Assert.False(result.Reachable);
        Assert.Equal((int)status, result.StatusCode);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task A_network_failure_means_the_docs_are_not_reachable_and_gives_an_error()
    {
        GatewayDocsResponse result = await CheckAsync(new FakeHandler(_ => throw new HttpRequestException("No such host is known.")));

        Assert.False(result.Reachable);
        Assert.Null(result.StatusCode);
        Assert.Equal("No such host is known.", result.Error);
    }

    [Fact]
    public async Task A_timeout_means_the_docs_are_not_reachable_and_gives_an_error()
    {
        GatewayDocsResponse result = await CheckAsync(new FakeHandler(_ => throw new TaskCanceledException("The request timed out.")));

        Assert.False(result.Reachable);
        Assert.Null(result.StatusCode);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task A_cancelled_request_stops_the_check_and_is_not_reported_as_unreachable()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new FakeHandler(_ =>
        {
            cancellation.Cancel();
            throw new TaskCanceledException("The caller cancelled.");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => GatewayDocs.CheckAsync(new HttpClient(handler), Page, cancellation.Token));
    }

    [Fact]
    public void Each_gateway_has_its_docs_page()
    {
        Assert.Contains(GatewayDocs.Pages, p =>
            p.Gateway == GatewayCodes.AllSecure && p.Url.AbsoluteUri == "https://asxgw.com/documentation/api?xml");
        Assert.Contains(GatewayDocs.Pages, p =>
            p.Gateway == GatewayCodes.Cybersource &&
            p.Url.AbsoluteUri == "https://developer.cybersource.com/api-reference-assets/index.html#pay-by-link_payment-links_create-a-payment-link");
    }
}
