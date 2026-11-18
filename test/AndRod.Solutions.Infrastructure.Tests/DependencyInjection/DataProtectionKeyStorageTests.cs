using System.Security.Cryptography;
using AndRod.Solutions.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.Tests.DependencyInjection;

public sealed class DataProtectionKeyStorageTests : IDisposable
{
    private const string SECRET = "s3cret-Pa55word";

    private readonly KeyStorageTestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    private DataProtectionKeyOptions FileSystemWithCertificate(CertificateFileOptions certificate) =>
        new()
        {
            Storage = KeyStorageKind.FileSystem,
            KeyDirectory = _env.KeyDirectory,
            Protection = KeyProtectionKind.Certificate,
            Certificate = certificate,
        };

    private DataProtectionKeyOptions SqliteWithCertificate(CertificateFileOptions certificate) =>
        new()
        {
            Storage = KeyStorageKind.Sqlite,
            SqliteConnectionString = $"Data Source={_env.SqliteKeyDatabase}",
            Protection = KeyProtectionKind.Certificate,
            Certificate = certificate,
        };

    /// <summary>Encrypts with one application instance and decrypts with a new one, as after a restart.</summary>
    private static void AssertSurvivesRestart(DataProtectionKeyOptions keyOptions)
    {
        string payload;
        using (ServiceProvider first = KeyStorageTestEnvironment.BuildInstance(keyOptions))
        {
            payload = KeyStorageTestEnvironment.Protector(first).Protect(SECRET);
        }

        using ServiceProvider restarted = KeyStorageTestEnvironment.BuildInstance(keyOptions);
        Assert.Equal(SECRET, KeyStorageTestEnvironment.Protector(restarted).Unprotect(payload));
    }

    private static void AssertKeyXmlIsEncrypted(IReadOnlyCollection<string> keyXml)
    {
        Assert.NotEmpty(keyXml);
        Assert.All(
            keyXml,
            xml =>
            {
                Assert.Contains("encryptedSecret", xml);
                Assert.DoesNotContain("<masterKey", xml);
            }
        );
    }

    [Fact]
    public void FileSystemWithCertificate_SurvivesRestart()
    {
        AssertSurvivesRestart(FileSystemWithCertificate(_env.CreateCertificate("current")));
    }

    [Fact]
    public void FileSystemWithCertificate_StoresKeysEncrypted()
    {
        AssertSurvivesRestart(FileSystemWithCertificate(_env.CreateCertificate("current")));

        AssertKeyXmlIsEncrypted(
            [.. Directory.GetFiles(_env.KeyDirectory, "*.xml").Select(File.ReadAllText)]
        );
    }

    [Fact]
    public void SqliteWithCertificate_SurvivesRestart()
    {
        AssertSurvivesRestart(SqliteWithCertificate(_env.CreateCertificate("current")));
    }

    [Fact]
    public void SqliteWithCertificate_CreatesDedicatedDatabaseAndStoresKeysEncrypted()
    {
        AssertSurvivesRestart(SqliteWithCertificate(_env.CreateCertificate("current")));

        Assert.True(File.Exists(_env.SqliteKeyDatabase));

        using SqliteConnection connection = new($"Data Source={_env.SqliteKeyDatabase}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT \"Xml\" FROM \"DataProtectionKeys\"";
        using SqliteDataReader reader = command.ExecuteReader();

        List<string> keyXml = [];
        while (reader.Read())
        {
            keyXml.Add(reader.GetString(0));
        }

        AssertKeyXmlIsEncrypted(keyXml);
    }

    [Fact]
    public void RotatedCertificate_OldKeysAreReadableOnlyWithThePreviousCertificate()
    {
        CertificateFileOptions oldCertificate = _env.CreateCertificate("old");
        CertificateFileOptions newCertificate = _env.CreateCertificate("new");

        string payload;
        using (
            ServiceProvider before = KeyStorageTestEnvironment.BuildInstance(
                FileSystemWithCertificate(oldCertificate)
            )
        )
        {
            payload = KeyStorageTestEnvironment.Protector(before).Protect(SECRET);
        }

        // Rotated without keeping the old certificate: the old key cannot be decrypted.
        using (
            ServiceProvider forgotten = KeyStorageTestEnvironment.BuildInstance(
                FileSystemWithCertificate(newCertificate)
            )
        )
        {
            Assert.ThrowsAny<CryptographicException>(() =>
                KeyStorageTestEnvironment.Protector(forgotten).Unprotect(payload)
            );
        }

        // Rotated correctly.
        DataProtectionKeyOptions rotated = FileSystemWithCertificate(newCertificate);
        rotated.PreviousCertificates.Add(oldCertificate);

        using ServiceProvider after = KeyStorageTestEnvironment.BuildInstance(rotated);
        Assert.Equal(SECRET, KeyStorageTestEnvironment.Protector(after).Unprotect(payload));
    }

    [Fact]
    public void FileSystemWithDpapi_OnWindows_SurvivesRestart()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI is only available on Windows.");

        AssertSurvivesRestart(
            new DataProtectionKeyOptions
            {
                Storage = KeyStorageKind.FileSystem,
                KeyDirectory = _env.KeyDirectory,
                Protection = KeyProtectionKind.Dpapi,
            }
        );
    }

    [Fact]
    public void SqliteWithDpapi_OnWindows_SurvivesRestart()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI is only available on Windows.");

        AssertSurvivesRestart(
            new DataProtectionKeyOptions
            {
                Storage = KeyStorageKind.Sqlite,
                SqliteConnectionString = $"Data Source={_env.SqliteKeyDatabase}",
                Protection = KeyProtectionKind.Dpapi,
            }
        );
    }
}
