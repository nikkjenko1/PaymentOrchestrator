using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography.X509Certificates;

namespace PaymentOrchestrator.Services;

public static class KeyProtection
{
    public static IDataProtectionBuilder ProtectKeysFromConfiguration(this IDataProtectionBuilder dataProtection, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("DataProtection:EncryptKeys"))
        {
            return dataProtection;
        }

        return dataProtection.ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(
            configuration["DataProtection:CertificatePath"] ?? throw new InvalidOperationException("DataProtection:CertificatePath is missing."),
            configuration["DataProtection:CertificatePassword"]));
    }
}
