using System.ComponentModel.DataAnnotations;

namespace PaymentOrchestrator.Contracts;

public static class GatewayCodes
{
    public const string Cybersource = "Cybersource";
    public const string AllSecure = "AllSecure";
}

public sealed record GatewayAccountResponse(Guid Id, string UserId, string GatewayCode, bool Sandbox);

public sealed record CybersourceCredentials([Required] string MerchantId, [Required] string KeyId, [Required][Base64String] string SecretKey);

public sealed record AllSecureCredentials([Required] string ApiKey, [Required] string ApiUser, [Required] string ApiPassword, [Required] string SharedSecret);

public sealed record SaveCybersourceAccountRequest([Required] string UserId, bool Sandbox, [Required] CybersourceCredentials Credentials);

public sealed record SaveAllSecureAccountRequest([Required] string UserId, bool Sandbox, [Required] AllSecureCredentials Credentials);
