using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AndRod.Solutions.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.Tests.DependencyInjection;

/// <summary>
/// A temporary directory for key rings, SQLite key databases and self-signed test certificates.
/// Deleted on dispose.
/// </summary>
public sealed class KeyStorageTestEnvironment : IDisposable
{
    public const string PURPOSE = "AndRod.Solutions.Tests";

    public string Root { get; } =
        Path.Combine(Path.GetTempPath(), "androd-dp-tests", Guid.NewGuid().ToString("N"));

    public KeyStorageTestEnvironment() => Directory.CreateDirectory(Root);

    public string KeyDirectory => Path.Combine(Root, "keys");

    /// <summary>In a subdirectory that does not exist yet, to verify it gets created.</summary>
    public string SqliteKeyDatabase => Path.Combine(Root, "keystore", "dp-keys.db");

    public CertificateFileOptions CreateCertificate(string name, string? password = "test-password")
    {
        using RSA rsa = RSA.Create(2048);
        CertificateRequest request = new(
            $"CN=AndRod Data Protection Test {name}",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        using X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(1)
        );

        string path = Path.Combine(Root, $"{name}.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, password));
        return new CertificateFileOptions { Path = path, Password = password };
    }

    /// <summary>Builds a separate service provider, i.e. a fresh application instance reading the persisted key ring.</summary>
    public static ServiceProvider BuildInstance(DataProtectionKeyOptions keyOptions) =>
        new ServiceCollection()
            .AddInfrastructure(o => o.UseSqlite("Data Source=:memory:"), keyOptions)
            .BuildServiceProvider();

    public static IDataProtector Protector(ServiceProvider provider) =>
        provider.GetRequiredService<IDataProtectionProvider>().CreateProtector(PURPOSE);

    public void Dispose()
    {
        // Pooled SQLite connections keep the key database file open.
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort; the OS cleans up the temp directory eventually.
        }
    }
}
