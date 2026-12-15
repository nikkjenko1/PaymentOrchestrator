using System.Security.Cryptography;
using System.Text;

namespace PaymentOrchestrator.Services;

public static class Webhooks
{
    public const string TimestampHeader = "X-Webhook-Timestamp";
    public const string SignatureHeader = "X-Webhook-Signature";
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    public static string Sign(string secret, string timestamp, byte[] body)
    {
        byte[] signedMessage = [.. Encoding.UTF8.GetBytes(timestamp + "."), .. body];
        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signedMessage));
    }

    public static TimeSpan RetryDelay(int failedAttempts)
    {
        double minutesDoubledForEachFailure = Math.Pow(2, failedAttempts - 1);
        return TimeSpan.FromMinutes(Math.Min(minutesDoubledForEachFailure, MaxRetryDelay.TotalMinutes));
    }
}
