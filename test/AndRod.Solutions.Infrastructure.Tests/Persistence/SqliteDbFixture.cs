using AndRod.Solutions.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

/// <summary>
/// One in-memory SQLite database per test class instance, created by the migrations as in production. Each <see cref="CreateContext"/> call
/// returns a fresh DbContext (empty change tracker), so reads really rehydrate from the database.
/// </summary>
public sealed class SqliteDb : IDisposable
{
    /// <summary>
    /// In-memory key ring shared by all tests. Shared (not per test) because the EF model is cached
    /// per data protection provider; a new provider per test would rebuild the model every time.
    /// </summary>
    public static readonly IDataProtectionProvider DataProtection =
        new EphemeralDataProtectionProvider();

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AppDbContext> _options;

    public SqliteDb()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using AppDbContext db = CreateContext();
        db.Database.Migrate();
    }

    /// <param name="dataProtection">Key ring to use; defaults to <see cref="DataProtection"/>.</param>
    public AppDbContext CreateContext(IDataProtectionProvider? dataProtection = null) =>
        new(_options, dataProtection ?? DataProtection);

    /// <summary>A context with additional <paramref name="interceptors"/>, e.g. to simulate a concurrent write.</summary>
    public AppDbContext CreateContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<AppDbContext>(_options).AddInterceptors(interceptors).Options, DataProtection);

    public void Dispose() => _connection.Dispose();
}
