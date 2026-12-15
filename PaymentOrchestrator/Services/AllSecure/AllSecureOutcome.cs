using PaymentOrchestrator.Contracts;
using System.Text.Json.Nodes;

namespace PaymentOrchestrator.Services.AllSecure;

public static class AllSecureOutcome
{
    private const string SerbiaCountryCode = "RS";
    private const string DinaCard = "DINACARD";

    // ==================== Status from a gateway answer ====================

    public static TransactionStatus? FromTransaction(JsonNode? answer)
    {
        if (answer is null)
        {
            return null;
        }

        if (!GatewayReportedSuccess(answer))
        {
            return TransactionStatus.Declined;
        }

        return answer["returnType"]?.GetValue<string>().ToUpperInvariant() switch
        {
            "FINISHED" => TransactionStatus.Succeeded,
            "REDIRECT" => TransactionStatus.RedirectRequired,
            _ => TransactionStatus.Pending
        };
    }

    public static TransactionStatus? FromStatus(JsonNode? answer)
    {
        if (answer is null || !GatewayReportedSuccess(answer))
        {
            return null;
        }

        return answer["transactionStatus"]?.GetValue<string>().ToUpperInvariant() switch
        {
            "SUCCESS" => TransactionStatus.Succeeded,
            "ERROR" or "CANCELLED" => TransactionStatus.Declined,
            _ => null
        };
    }

    public static TransactionStatus? FromCallback(JsonNode callback)
    {
        return callback["result"]?.GetValue<string>().ToUpperInvariant() switch
        {
            "OK" => TransactionStatus.Succeeded,
            "ERROR" => TransactionStatus.Declined,
            _ => null
        };
    }

    // ==================== Details of an answer ====================

    public static bool GatewayDoesNotKnowTransaction(JsonNode? statusAnswer)
    {
        return statusAnswer?["success"]?.GetValue<bool>() == false;
    }

    public static string? ErrorOf(JsonNode answer)
    {
        JsonNode? firstError = answer["errors"] is JsonArray { Count: > 0 } errors ? errors[0] : null;
        string? code = firstError?["errorCode"]?.ToString() ?? answer["code"]?.ToString();
        string? text = answer["message"]?.ToString() ?? firstError?["adapterMessage"]?.ToString() ?? firstError?["errorMessage"]?.ToString();
        return code is null && text is null ? null : $"{code} {text}".Trim();
    }

    public static string BillingCountry(string? binCountry, string? brand)
    {
        bool countryUnknown = string.IsNullOrEmpty(binCountry) || binCountry.Equals("unknown", StringComparison.OrdinalIgnoreCase);
        bool isDinaCard = string.Equals(binCountry, DinaCard, StringComparison.OrdinalIgnoreCase)
            || string.Equals(brand, DinaCard, StringComparison.OrdinalIgnoreCase);
        return countryUnknown || isDinaCard ? SerbiaCountryCode : binCountry!;
    }

    private static bool GatewayReportedSuccess(JsonNode answer)
    {
        return answer["success"]?.GetValue<bool>() == true;
    }
}
