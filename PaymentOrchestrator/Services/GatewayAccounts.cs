using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using PaymentOrchestrator.Contracts;
using PaymentOrchestrator.Database;
using System.Text.Json;

namespace PaymentOrchestrator.Services;

public static class GatewayAccounts
{
    private const string CredentialsPurpose = "GatewayAccount.Credentials";

    public static string ProtectJson<T>(this IDataProtectionProvider protection, string purpose, T value)
    {
        return protection.CreateProtector(purpose).Protect(JsonSerializer.Serialize(value, OutboundHttp.Json));
    }

    public static T UnprotectJson<T>(this IDataProtectionProvider protection, string purpose, string protectedJson)
    {
        return JsonSerializer.Deserialize<T>(protection.CreateProtector(purpose).Unprotect(protectedJson), OutboundHttp.Json)!;
    }

    public static T ReadCredentials<T>(this IDataProtectionProvider protection, GatewayAccount account)
    {
        return protection.UnprotectJson<T>(CredentialsPurpose, account.ProtectedCredentials);
    }

    public static async Task<GatewayAccountResponse> SaveAsync(
        AppDbContext db, IDataProtectionProvider protection, string gatewayCode, string userId, bool sandbox, object credentials)
    {
        string protectedCredentials = protection.ProtectJson(CredentialsPurpose, credentials);
        GatewayAccount? account = await db.GatewayAccounts.FirstOrDefaultAsync(a => a.UserId == userId && a.GatewayCode == gatewayCode && a.Sandbox == sandbox);
        if (account is null)
        {
            account = new GatewayAccount { UserId = userId, GatewayCode = gatewayCode, Sandbox = sandbox, ProtectedCredentials = protectedCredentials };
            db.GatewayAccounts.Add(account);
        }
        else
        {
            account.ProtectedCredentials = protectedCredentials;
        }

        await db.SaveChangesAsync();
        return new GatewayAccountResponse(account.Id, account.UserId, account.GatewayCode, account.Sandbox);
    }
}
