using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Infrastructure.Persistence.Secrets;

/// <summary>
/// Dedicated database for the Data Protection key ring, deliberately separate from <see cref="AppDbContext"/>
/// so the keys are not stored next to the secrets they protect.
/// </summary>
internal sealed class DataProtectionKeysDbContext(DbContextOptions<DataProtectionKeysDbContext> options)
    : DbContext(options),
        IDataProtectionKeyContext
{
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
}

/// <summary>
/// Creates the key database (and its directory) before Data Protection reads the key ring for the first time,
/// so the host cannot forget it. Runs when <see cref="KeyManagementOptions"/> is first resolved.
/// </summary>
/// <remarks>Uses <c>EnsureCreated</c>, which is why the key database must be dedicated to the keys.</remarks>
internal sealed class EnsureDataProtectionKeysDatabaseCreated(
    IServiceScopeFactory scopeFactory,
    string connectionString
) : IConfigureOptions<KeyManagementOptions>
{
    public void Configure(KeyManagementOptions options)
    {
        string? directory = Path.GetDirectoryName(
            Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource)
        );
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using IServiceScope scope = scopeFactory.CreateScope();
        scope.ServiceProvider.GetRequiredService<DataProtectionKeysDbContext>().Database.EnsureCreated();
    }
}
