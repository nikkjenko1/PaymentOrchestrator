using PaymentOrchestrator.Contracts;
using PaymentOrchestrator.Services.AllSecure;
using System.Text.Json.Nodes;

namespace PaymentOrchestrator.Tests;

public sealed class AllSecureOutcomeTests
{
    [Fact]
    public void A_finished_answer_reads_as_paid()
    {
        Assert.Equal(TransactionStatus.Succeeded, AllSecureOutcome.FromTransaction(Json("""{"success":true,"returnType":"FINISHED"}""")));
    }

    [Fact]
    public void A_redirect_answer_waits_for_the_customer_and_is_not_a_decline()
    {
        Assert.Equal(TransactionStatus.RedirectRequired, AllSecureOutcome.FromTransaction(Json("""{"success":true,"returnType":"REDIRECT"}""")));
    }

    [Theory]
    [InlineData("PENDING")]
    [InlineData("HTML")]
    public void An_unfinished_answer_stays_pending(string returnType)
    {
        Assert.Equal(TransactionStatus.Pending, AllSecureOutcome.FromTransaction(Json($$"""{"success":true,"returnType":"{{returnType}}"}""")));
    }

    [Fact]
    public void A_refused_answer_reads_as_declined()
    {
        Assert.Equal(TransactionStatus.Declined, AllSecureOutcome.FromTransaction(Json("""{"success":false,"returnType":"ERROR"}""")));
    }

    [Fact]
    public void No_gateway_answer_leaves_the_transaction_as_it_was()
    {
        Assert.Null(AllSecureOutcome.FromTransaction(null));
    }

    [Fact]
    public void A_status_answer_of_success_reads_as_paid()
    {
        Assert.Equal(TransactionStatus.Succeeded, AllSecureOutcome.FromStatus(Json("""{"success":true,"transactionStatus":"SUCCESS"}""")));
    }

    [Theory]
    [InlineData("ERROR")]
    [InlineData("CANCELLED")]
    public void A_status_answer_of_error_or_cancelled_reads_as_declined(string transactionStatus)
    {
        Assert.Equal(TransactionStatus.Declined, AllSecureOutcome.FromStatus(Json($$"""{"success":true,"transactionStatus":"{{transactionStatus}}"}""")));
    }

    [Fact]
    public void A_failed_status_request_keeps_the_transaction_pending()
    {
        Assert.Null(AllSecureOutcome.FromStatus(Json("""{"success":false}""")));
        Assert.Null(AllSecureOutcome.FromStatus(null));
    }

    [Fact]
    public void A_status_answer_that_is_still_open_changes_nothing()
    {
        Assert.Null(AllSecureOutcome.FromStatus(Json("""{"success":true,"transactionStatus":"PENDING"}""")));
    }

    [Fact]
    public void An_OK_callback_reads_as_paid()
    {
        Assert.Equal(TransactionStatus.Succeeded, AllSecureOutcome.FromCallback(Json("""{"result":"OK"}""")!));
    }

    [Fact]
    public void An_ERROR_callback_reads_as_declined()
    {
        Assert.Equal(TransactionStatus.Declined, AllSecureOutcome.FromCallback(Json("""{"result":"ERROR"}""")!));
    }

    [Fact]
    public void A_callback_that_is_not_final_changes_nothing()
    {
        Assert.Null(AllSecureOutcome.FromCallback(Json("""{"result":"REDIRECT"}""")!));
    }

    [Fact]
    public void A_declined_answer_keeps_the_gateway_error_code()
    {
        JsonNode answer = Json(
            """{"success":false,"errors":[{"errorCode":2003,"errorMessage":"Transaction declined","adapterMessage":"Insufficient funds"}]}""")!;
        Assert.Contains("2003", AllSecureOutcome.ErrorOf(answer));
    }

    [Fact]
    public void An_ERROR_callback_keeps_the_gateway_error_code()
    {
        JsonNode callback = Json("""{"result":"ERROR","code":2003,"message":"Transaction declined"}""")!;
        Assert.Contains("2003", AllSecureOutcome.ErrorOf(callback));
    }

    [Theory]
    [InlineData(null, "VISA")]
    [InlineData("", "VISA")]
    [InlineData("unknown", "MASTERCARD")]
    [InlineData("DE", "DINACARD")]
    public void A_DinaCard_or_an_unknown_country_bills_to_Serbia(string? binCountry, string brand)
    {
        Assert.Equal("RS", AllSecureOutcome.BillingCountry(binCountry, brand));
    }

    [Fact]
    public void A_known_country_is_kept()
    {
        Assert.Equal("DE", AllSecureOutcome.BillingCountry("DE", "VISA"));
    }

    private static JsonNode? Json(string json)
    {
        return JsonNode.Parse(json);
    }
}
