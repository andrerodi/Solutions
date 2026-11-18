using FluentValidation;
using Microsoft.Data.Sqlite;

namespace AndRod.Solutions.Infrastructure.DependencyInjection;

/// <summary>Where the Data Protection key ring is persisted.</summary>
public enum KeyStorageKind
{
    /// <summary>One XML file per key in <see cref="DataProtectionKeyOptions.KeyDirectory"/>.</summary>
    FileSystem,

    /// <summary>A dedicated SQLite database, see <see cref="DataProtectionKeyOptions.SqliteConnectionString"/>.</summary>
    Sqlite,
}

/// <summary>How the persisted keys are encrypted at rest.</summary>
public enum KeyProtectionKind
{
    /// <summary>X.509 certificate (PFX file); works on every platform.</summary>
    Certificate,

    /// <summary>Windows DPAPI; Windows only.</summary>
    Dpapi,
}

/// <summary>A certificate loaded from a PFX file.</summary>
public sealed class CertificateFileOptions
{
    /// <summary>Path to the PFX file, including the private key.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Password of the PFX file. Supply it from a secret store or environment variable, not appsettings.json.</summary>
    public string? Password { get; set; }
}

/// <summary>
/// Where the Data Protection key ring (which encrypts every stored <c>Secret</c>) lives and how it is protected.
/// Bindable from configuration, e.g. <c>configuration.GetSection(DataProtectionKeyOptions.SECTION_NAME).Get&lt;DataProtectionKeyOptions&gt;()</c>.
/// </summary>
/// <example>
/// <code>
/// "DataProtection": {
///   "Storage": "Sqlite",
///   "SqliteConnectionString": "Data Source=/var/lib/androd/dp-keys.db",
///   "Protection": "Certificate",
///   "Certificate": { "Path": "/etc/androd/dp-cert.pfx" },
///   "PreviousCertificates": [ { "Path": "/etc/androd/dp-cert-2025.pfx" } ]
/// }
/// </code>
/// </example>
public sealed class DataProtectionKeyOptions
{
    public const string SECTION_NAME = "DataProtection";

    public KeyStorageKind Storage { get; set; }

    /// <summary>Directory for <see cref="KeyStorageKind.FileSystem"/>. Must survive redeployments and be backed up.</summary>
    public string? KeyDirectory { get; set; }

    /// <summary>
    /// Connection string for <see cref="KeyStorageKind.Sqlite"/>. Use a dedicated database file, separate from the
    /// application database, so a stolen application database does not contain the keys.
    /// </summary>
    public string? SqliteConnectionString { get; set; }

    public KeyProtectionKind Protection { get; set; }

    /// <summary>Certificate that encrypts new keys, for <see cref="KeyProtectionKind.Certificate"/>.</summary>
    public CertificateFileOptions? Certificate { get; set; }

    /// <summary>
    /// Certificates that encrypted older keys. Keep the old certificate here after rotating
    /// <see cref="Certificate"/>, otherwise keys written with it (and all secrets they protect) become unreadable.
    /// </summary>
    public List<CertificateFileOptions> PreviousCertificates { get; set; } = [];

    /// <summary>
    /// For <see cref="KeyProtectionKind.Dpapi"/>: <see langword="true"/> lets every account on the machine decrypt
    /// the keys; <see langword="false"/> (default) restricts them to the account the application runs as.
    /// </summary>
    public bool DpapiProtectToLocalMachine { get; set; }
}

internal sealed class DataProtectionKeyOptionsValidator : AbstractValidator<DataProtectionKeyOptions>
{
    public static readonly DataProtectionKeyOptionsValidator Instance = new();

    public DataProtectionKeyOptionsValidator()
    {
        RuleFor(x => x.Storage).IsInEnum().WithMessage("Unknown key storage.");
        RuleFor(x => x.Protection).IsInEnum().WithMessage("Unknown key protection.");

        When(
            x => x.Storage == KeyStorageKind.FileSystem,
            () =>
                RuleFor(x => x.KeyDirectory)
                    .NotEmpty()
                    .WithMessage("KeyDirectory is required for file system key storage.")
        );

        When(
            x => x.Storage == KeyStorageKind.Sqlite,
            () =>
                RuleFor(x => x.SqliteConnectionString)
                    .NotEmpty()
                    .WithMessage("SqliteConnectionString is required for SQLite key storage.")
                    .Must(BeAPersistentSqliteFile)
                    .WithMessage(
                        "SqliteConnectionString must point to a database file; in-memory databases lose the keys."
                    )
        );

        When(
            x => x.Protection == KeyProtectionKind.Certificate,
            () =>
            {
                RuleFor(x => x.Certificate)
                    .NotNull()
                    .WithMessage("Certificate is required for certificate key protection.");
                RuleFor(x => x.Certificate!)
                    .SetValidator(CertificateFileOptionsValidator.Instance)
                    .When(x => x.Certificate is not null);
            }
        );

        RuleForEach(x => x.PreviousCertificates).SetValidator(CertificateFileOptionsValidator.Instance);

        When(
            x => x.Protection == KeyProtectionKind.Dpapi,
            () =>
                RuleFor(x => x.Protection)
                    .Must(_ => OperatingSystem.IsWindows())
                    .WithMessage("DPAPI key protection is only available on Windows.")
        );
    }

    private static bool BeAPersistentSqliteFile(string? connectionString)
    {
        try
        {
            SqliteConnectionStringBuilder builder = new(connectionString);
            return builder.Mode != SqliteOpenMode.Memory
                && !string.IsNullOrWhiteSpace(builder.DataSource)
                && builder.DataSource != ":memory:";
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private sealed class CertificateFileOptionsValidator : AbstractValidator<CertificateFileOptions>
    {
        public static readonly CertificateFileOptionsValidator Instance = new();

        public CertificateFileOptionsValidator()
        {
            RuleFor(x => x.Path)
                .NotEmpty()
                .WithMessage("Certificate path is required.")
                .Must(File.Exists)
                .WithMessage(x => $"Certificate file '{x.Path}' does not exist.");
        }
    }
}
