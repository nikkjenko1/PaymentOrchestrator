using System.Security.Cryptography;
using System.Text;

namespace PaymentOrchestrator.Services.AllSecure;

public static class AllSecureSignature
{
    public const string ContentType = "application/json; charset=utf-8";

    public static string Build(string method, byte[] body, string contentType, string date, string requestUri, string sharedSecret)
    {
        string bodyHash = Convert.ToHexStringLower(SHA512.HashData(body));
        string message = string.Join('\n', method.ToUpperInvariant(), bodyHash, contentType, date, requestUri);
        return Convert.ToBase64String(HMACSHA512.HashData(Encoding.UTF8.GetBytes(sharedSecret), Encoding.UTF8.GetBytes(message)));
    }

    public static bool IsValid(string? signature, string method, byte[] body, string contentType, string date, string requestUri, string sharedSecret)
    {
        return !string.IsNullOrEmpty(signature) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(signature),
            Encoding.UTF8.GetBytes(Build(method, body, contentType, date, requestUri, sharedSecret)));
    }
}
