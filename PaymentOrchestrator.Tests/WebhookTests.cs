using PaymentOrchestrator.Services;
using System.Text;

namespace PaymentOrchestrator.Tests;

public sealed class WebhookTests
{
    private const string SignatureFromPythonHmac = "fa90fd4f25cb5ee3b6a46c8190e8b52d1b4c6614cbadf3eef31af44b8d427201";

    [Fact]
    public void The_signature_is_an_HMAC_of_the_timestamp_and_the_body()
    {
        Assert.Equal(SignatureFromPythonHmac, Webhooks.Sign("whsec-test", "1700000000", Encoding.UTF8.GetBytes("{\"eventId\":1}")));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(7, 60)]
    [InlineData(20, 60)]
    [InlineData(35, 60)]
    [InlineData(75, 60)]
    [InlineData(1025, 60)]
    public void A_failed_delivery_waits_twice_as_long_each_time_but_at_most_one_hour(int attempts, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), Webhooks.RetryDelay(attempts));
    }
}
