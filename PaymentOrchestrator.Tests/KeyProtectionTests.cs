using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PaymentOrchestrator.Services;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PaymentOrchestrator.Tests;

public sealed class KeyProtectionTests : IDisposable
{
    private const string CertificatePassword = "test-password";
    private readonly string folder = Directory.CreateTempSubdirectory("key-protection-").FullName;

    public void Dispose()
    {
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void By_default_the_key_is_stored_without_encryption()
    {
        string keyXml = StoreOneKey([]);

        Assert.Contains("<value>", keyXml);
        Assert.DoesNotContain("<encryptedSecret", keyXml);
    }

    [Fact]
    public void EncryptKeys_true_stores_the_key_encrypted_with_the_certificate()
    {
        string keyXml = StoreOneKey(new()
        {
            ["DataProtection:EncryptKeys"] = "true",
            ["DataProtection:CertificatePath"] = WriteTestCertificate(),
            ["DataProtection:CertificatePassword"] = CertificatePassword,
        });

        Assert.Contains("<encryptedSecret", keyXml);
        Assert.DoesNotContain("<value>", keyXml);
    }

    [Fact]
    public void EncryptKeys_true_without_a_certificate_path_stops_the_startup()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => StoreOneKey(new() { ["DataProtection:EncryptKeys"] = "true" }));

        Assert.Contains("DataProtection:CertificatePath", error.Message);
    }

    private string StoreOneKey(Dictionary<string, string?> settings)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        string keysFolder = Directory.CreateDirectory(Path.Combine(folder, "keys")).FullName;
        IDataProtectionBuilder dataProtection = new ServiceCollection().AddDataProtection()
            .SetApplicationName("PaymentOrchestrator.Tests")
            .PersistKeysToFileSystem(new DirectoryInfo(keysFolder))
            .ProtectKeysFromConfiguration(configuration);
        using ServiceProvider services = dataProtection.Services.BuildServiceProvider();

        IDataProtector protector = services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test");
        Assert.Equal("secret", protector.Unprotect(protector.Protect("secret")));
        return File.ReadAllText(Assert.Single(Directory.GetFiles(keysFolder, "key-*.xml")));
    }

    private string WriteTestCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        CertificateRequest request = new("CN=PaymentOrchestrator.Tests", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string path = Path.Combine(folder, "keys.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, CertificatePassword));
        return path;
    }
}
