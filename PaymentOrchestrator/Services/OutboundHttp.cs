using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PaymentOrchestrator.Services;

public static class OutboundHttp
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string FormatAmount(decimal amount)
    {
        return amount.ToString("F2", CultureInfo.InvariantCulture);
    }

    public static bool IsNetworkFailure(Exception exception)
    {
        return exception is HttpRequestException or TaskCanceledException;
    }
}
