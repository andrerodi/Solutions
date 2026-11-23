using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AndRod.Solutions.Infrastructure.Persistence;

/// <summary>
/// Creates the <see cref="AppDbContext"/> for the EF Core tools, e.g. <c>dotnet ef migrations add</c>,
/// without starting the web host and its key ring.
/// </summary>
/// <remarks>
/// The tools only need the model, not real data: the connection string is a placeholder and the secret
/// protector uses a throw-away key ring, which changes neither the schema nor the generated migrations.
/// </remarks>
internal sealed class AppDbContextDesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options;

        return new AppDbContext(options, new EphemeralDataProtectionProvider());
    }
}
