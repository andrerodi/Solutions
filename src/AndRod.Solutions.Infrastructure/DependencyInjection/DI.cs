using System.Security.Cryptography.X509Certificates;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Persistence.Events;
using AndRod.Solutions.Infrastructure.Persistence.Secrets;
using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Infrastructure.DependencyInjection;

public static class DI
{
    /// <summary>
    /// Application name shared by every instance that must read the same secrets. Data Protection
    /// isolates key usage per application name, so changing it makes stored secrets unreadable.
    /// </summary>
    public const string DATA_PROTECTION_APPLICATION_NAME = "AndRod.Solutions";

    /// <summary>
    /// Adds the <see cref="AppDbContext"/> (also as <see cref="IAppDbContext"/> for the application handlers)
    /// and ASP.NET Core Data Protection, which encrypts secrets at rest. Domain events raised on aggregates are
    /// published through Mediator's <see cref="Mediator.IPublisher"/> once their changes are committed, so an
    /// <see cref="Mediator.IPublisher"/> must be registered too, e.g. by <c>AddApplicationServices</c>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configureDbContext">Configures the database provider, e.g. <c>o => o.UseNpgsql(...)</c>.</param>
    /// <param name="keyOptions">Where the key ring is stored and how it is protected.</param>
    /// <param name="configureDataProtection">Optional further Data Protection settings, e.g. the key lifetime.</param>
    /// <exception cref="ValidationException"><paramref name="keyOptions"/> is invalid, e.g. a missing certificate file.</exception>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        Action<DbContextOptionsBuilder> configureDbContext,
        DataProtectionKeyOptions keyOptions,
        Action<IDataProtectionBuilder>? configureDataProtection = null
    )
    {
        ArgumentNullException.ThrowIfNull(configureDbContext);
        ArgumentNullException.ThrowIfNull(keyOptions);

        // Fail at startup, not when the first secret is read.
        DataProtectionKeyOptionsValidator.Instance.ValidateAndThrow(keyOptions);

        IDataProtectionBuilder dataProtection = services
            .AddDataProtection()
            .SetApplicationName(DATA_PROTECTION_APPLICATION_NAME);

        PersistKeys(services, dataProtection, keyOptions);
        ProtectKeys(dataProtection, keyOptions);
        configureDataProtection?.Invoke(dataProtection);

        // Scoped like the context: it holds the domain events of that context's save and transaction.
        services.AddLogging();
        services.TryAddScoped<DomainEventDispatchInterceptor>();
        services.AddDbContext<AppDbContext>(
            (sp, o) =>
            {
                configureDbContext(o);
                o.AddInterceptors(sp.GetRequiredService<DomainEventDispatchInterceptor>());
            }
        );
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        return services;
    }

    private static void PersistKeys(
        IServiceCollection services,
        IDataProtectionBuilder dataProtection,
        DataProtectionKeyOptions keyOptions
    )
    {
        switch (keyOptions.Storage)
        {
            case KeyStorageKind.FileSystem:
                dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyOptions.KeyDirectory!));
                break;

            case KeyStorageKind.Sqlite:
                string connectionString = keyOptions.SqliteConnectionString!;
                services.AddDbContext<DataProtectionKeysDbContext>(o => o.UseSqlite(connectionString));
                services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(
                    sp => new EnsureDataProtectionKeysDatabaseCreated(
                        sp.GetRequiredService<IServiceScopeFactory>(),
                        connectionString
                    )
                );
                dataProtection.PersistKeysToDbContext<DataProtectionKeysDbContext>();
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(keyOptions), keyOptions.Storage, null);
        }
    }

    private static void ProtectKeys(IDataProtectionBuilder dataProtection, DataProtectionKeyOptions keyOptions)
    {
        switch (keyOptions.Protection)
        {
            case KeyProtectionKind.Certificate:
                dataProtection.ProtectKeysWithCertificate(LoadCertificate(keyOptions.Certificate!));
                break;

            case KeyProtectionKind.Dpapi:
                // Validated above; the check also satisfies the platform analyzer.
                if (!OperatingSystem.IsWindows())
                {
                    throw new PlatformNotSupportedException("DPAPI key protection is only available on Windows.");
                }

                dataProtection.ProtectKeysWithDpapi(keyOptions.DpapiProtectToLocalMachine);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(keyOptions), keyOptions.Protection, null);
        }

        // Independent of the current protection, so switching e.g. from a certificate to DPAPI keeps old keys readable.
        if (keyOptions.PreviousCertificates.Count > 0)
        {
            dataProtection.UnprotectKeysWithAnyCertificate([
                .. keyOptions.PreviousCertificates.Select(LoadCertificate),
            ]);
        }
    }

    private static X509Certificate2 LoadCertificate(CertificateFileOptions certificate) =>
        X509CertificateLoader.LoadPkcs12FromFile(certificate.Path, certificate.Password);
}
