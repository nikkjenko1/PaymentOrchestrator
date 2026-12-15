using PaymentOrchestrator.Services.AllSecure;
using System.Text;

namespace PaymentOrchestrator.Tests;

public sealed class AllSecureSignatureTests
{
    private const string Date = "Thu, 23 Mar 2023 10:34:47 GMT";
    private const string RequestUri = "/api/v3/transaction/test-key/debit";
    private const string Secret = "test-secret";
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("{\"merchantTransactionId\":\"abc\",\"amount\":\"9.99\"}");

    private const string SignatureFromPythonHmacOfDocumentedMessage =
        "2ady2vdxaZrMqDnoWMyMYx0R46iiNAng2UUSh/L85gLKWfVLzZ5UfJTQA3+hb+/et/SGfgGLr8mdAHPktA5a1w==";

    [Fact]
    public void The_signature_follows_the_documented_algorithm()
    {
        Assert.Equal(
            SignatureFromPythonHmacOfDocumentedMessage,
            AllSecureSignature.Build("POST", Body, AllSecureSignature.ContentType, Date, RequestUri, Secret));
    }

    [Fact]
    public void A_callback_with_the_right_signature_is_accepted()
    {
        Assert.True(AllSecureSignature.IsValid(
            SignatureFromPythonHmacOfDocumentedMessage, "POST", Body, AllSecureSignature.ContentType, Date, RequestUri, Secret));
    }

    [Fact]
    public void A_callback_with_a_changed_body_is_rejected()
    {
        byte[] changed = Encoding.UTF8.GetBytes("{\"merchantTransactionId\":\"abc\",\"amount\":\"0.01\"}");
        Assert.False(AllSecureSignature.IsValid(
            SignatureFromPythonHmacOfDocumentedMessage, "POST", changed, AllSecureSignature.ContentType, Date, RequestUri, Secret));
    }

    [Fact]
    public void A_callback_signed_with_another_secret_is_rejected()
    {
        Assert.False(AllSecureSignature.IsValid(
            SignatureFromPythonHmacOfDocumentedMessage, "POST", Body, AllSecureSignature.ContentType, Date, RequestUri, "other-secret"));
    }

    [Fact]
    public void A_callback_for_another_request_uri_is_rejected()
    {
        Assert.False(AllSecureSignature.IsValid(
            SignatureFromPythonHmacOfDocumentedMessage, "POST", Body, AllSecureSignature.ContentType, Date, "/api/allsecure/callback", Secret));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_callback_without_a_signature_is_rejected(string? signature)
    {
        Assert.False(AllSecureSignature.IsValid(signature, "POST", Body, AllSecureSignature.ContentType, Date, RequestUri, Secret));
    }
}
