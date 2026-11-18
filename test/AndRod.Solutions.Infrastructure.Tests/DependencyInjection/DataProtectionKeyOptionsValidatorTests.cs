using AndRod.Solutions.Infrastructure.DependencyInjection;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.Tests.DependencyInjection;

public sealed class DataProtectionKeyOptionsValidatorTests : IDisposable
{
    private readonly KeyStorageTestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    private static ValidationResult Validate(DataProtectionKeyOptions options) =>
        DataProtectionKeyOptionsValidator.Instance.Validate(options);

    private DataProtectionKeyOptions ValidOptions() =>
        new()
        {
            Storage = KeyStorageKind.FileSystem,
            KeyDirectory = _env.KeyDirectory,
            Protection = KeyProtectionKind.Certificate,
            Certificate = _env.CreateCertificate("current"),
        };

    private static void AssertError(ValidationResult result, string message) =>
        Assert.Contains(result.Errors, e => e.ErrorMessage == message);

    [Fact]
    public void ValidOptions_AreValid()
    {
        ValidationResult result = Validate(ValidOptions());

        Assert.True(result.IsValid, string.Join(", ", result.Errors));
    }

    [Fact]
    public void FileSystem_WithoutDirectory_ReportsError()
    {
        DataProtectionKeyOptions options = ValidOptions();
        options.KeyDirectory = null;

        AssertError(Validate(options), "KeyDirectory is required for file system key storage.");
    }

    [Fact]
    public void Sqlite_WithoutConnectionString_ReportsError()
    {
        DataProtectionKeyOptions options = ValidOptions();
        options.Storage = KeyStorageKind.Sqlite;

        AssertError(
            Validate(options),
            "SqliteConnectionString is required for SQLite key storage."
        );
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=keys;Mode=Memory")]
    public void Sqlite_InMemory_ReportsError(string connectionString)
    {
        DataProtectionKeyOptions options = ValidOptions();
        options.Storage = KeyStorageKind.Sqlite;
        options.SqliteConnectionString = connectionString;

        AssertError(
            Validate(options),
            "SqliteConnectionString must point to a database file; in-memory databases lose the keys."
        );
    }

    [Fact]
    public void Certificate_Missing_ReportsError()
    {
        DataProtectionKeyOptions options = ValidOptions();
        options.Certificate = null;

        AssertError(Validate(options), "Certificate is required for certificate key protection.");
    }

    [Fact]
    public void Certificate_FileDoesNotExist_ReportsError()
    {
        DataProtectionKeyOptions options = ValidOptions();
        string missing = Path.Combine(_env.Root, "missing.pfx");
        options.Certificate = new CertificateFileOptions { Path = missing };

        AssertError(Validate(options), $"Certificate file '{missing}' does not exist.");
    }

    [Fact]
    public void PreviousCertificate_FileDoesNotExist_ReportsError()
    {
        DataProtectionKeyOptions options = ValidOptions();
        string missing = Path.Combine(_env.Root, "old.pfx");
        options.PreviousCertificates.Add(new CertificateFileOptions { Path = missing });

        AssertError(Validate(options), $"Certificate file '{missing}' does not exist.");
    }

    [Fact]
    public void Dpapi_DoesNotRequireCertificate()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI is only available on Windows.");

        DataProtectionKeyOptions options = ValidOptions();
        options.Protection = KeyProtectionKind.Dpapi;
        options.Certificate = null;

        Assert.True(Validate(options).IsValid);
    }

    [Fact]
    public void Dpapi_OnNonWindows_FailsAtStartup()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only relevant on platforms without DPAPI.");

        DataProtectionKeyOptions options = ValidOptions();
        options.Protection = KeyProtectionKind.Dpapi;

        ValidationException exception = Assert.Throws<ValidationException>(() =>
            new ServiceCollection().AddInfrastructure(o => o.UseSqlite("Data Source=:memory:"), options)
        );
        Assert.Contains(
            exception.Errors,
            e => e.ErrorMessage == "DPAPI key protection is only available on Windows."
        );
    }

    [Fact]
    public void InvalidOptions_FailAtStartup()
    {
        DataProtectionKeyOptions options = ValidOptions();
        options.KeyDirectory = null;

        Assert.Throws<ValidationException>(() =>
            new ServiceCollection().AddInfrastructure(o => o.UseSqlite("Data Source=:memory:"), options)
        );
    }
}
