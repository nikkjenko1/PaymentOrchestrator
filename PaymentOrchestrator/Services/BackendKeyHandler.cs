using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;

namespace PaymentOrchestrator.Services;

public sealed class BackendKeyHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "BackendKey";
    private const string ApiKeyHeader = "X-Api-Key";
    private const string BackendUserName = "backend";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? expectedKey = configuration["Backend:ApiKey"];
        string? actsAsPortalUserId = configuration["Backend:UserId"];
        string? sentKey = Request.Headers[ApiKeyHeader];
        if (string.IsNullOrEmpty(actsAsPortalUserId) || !KeysMatch(expectedKey, sentKey))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        ClaimsIdentity portalUserWithoutRoles = new(
            [new Claim(ClaimTypes.NameIdentifier, actsAsPortalUserId), new Claim(ClaimTypes.Name, BackendUserName)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(portalUserWithoutRoles), SchemeName)));
    }

    private static bool KeysMatch(string? expectedKey, string? sentKey)
    {
        return !string.IsNullOrEmpty(expectedKey) && sentKey is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedKey), Encoding.UTF8.GetBytes(sentKey));
    }
}
