using System.Security.Cryptography;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Persistence.Secrets;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Secret = AndRod.Solutions.Base.Domain.ValueObjects.Secret;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class SecretPersistenceTests : IDisposable
{
    private const string PASSWORD = "s3cret-Pa55word";

    private readonly SqliteDb _db = new();

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OpcUaDataSource NewSource(Secret password) =>
        OpcUaDataSource.Create(
            "Line 1",
            OpcUaDataSourceConfiguration.Create(
                new Uri("opc.tcp://plc-01.local:4840"),
                "Basic256Sha256",
                "operator",
                password
            )
        );

    private async Task<OpcUaDataSource> SaveAsync(OpcUaDataSource source)
    {
        await using AppDbContext db = _db.CreateContext();
        db.DataSources.Add(source);
        await db.SaveChangesAsync(Ct);
        return source;
    }

    private static async Task<OpcUaDataSource> LoadAsync(AppDbContext db, DataSourceId id) =>
        (OpcUaDataSource)await db.DataSources.SingleAsync(x => x.Id == id, Ct);

    /// <summary>Reads the Password column as stored, bypassing the converter.</summary>
    private async Task<string> ReadRawPasswordColumnAsync()
    {
        await using AppDbContext db = _db.CreateContext();
        string table = db.Model.FindEntityType(typeof(DataSourceConfiguration))!.GetTableName()!;

        return await db
            .Database.SqlQueryRaw<string>($"SELECT \"Password\" AS \"Value\" FROM \"{table}\"")
            .SingleAsync(Ct);
    }

    [Fact]
    public async Task Password_RoundTripsInPlainText()
    {
        OpcUaDataSource original = await SaveAsync(NewSource(Secret.Create(PASSWORD).Value));

        await using AppDbContext db = _db.CreateContext();
        OpcUaDataSource loaded = await LoadAsync(db, original.Id);

        Assert.Equal(PASSWORD, loaded.Configuration.Password.Value);
    }

    [Fact]
    public async Task Password_IsStoredEncrypted()
    {
        await SaveAsync(NewSource(Secret.Create(PASSWORD).Value));

        string stored = await ReadRawPasswordColumnAsync();

        Assert.NotEmpty(stored);
        Assert.DoesNotContain(PASSWORD, stored);
        Assert.Equal(PASSWORD, SqliteDb.DataProtection.CreateProtector(SecretValueConverter.PURPOSE).Unprotect(stored));
    }

    [Fact]
    public async Task S7PlusPassword_IsEncryptedAtRest()
    {
        S7PlusDataSource source = S7PlusDataSource.Create(
            "PLC 1",
            S7PlusDataSourceConfiguration.Create(
                "plc-02.local",
                S7PlusSecurityMode.Tls,
                "operator",
                Secret.Create(PASSWORD).Value,
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(2)
            )
        );
        await using (AppDbContext save = _db.CreateContext())
        {
            save.DataSources.Add(source);
            await save.SaveChangesAsync(Ct);
        }

        string stored = await ReadRawPasswordColumnAsync();

        Assert.NotEmpty(stored);
        Assert.DoesNotContain(PASSWORD, stored);
        Assert.Equal(PASSWORD, SqliteDb.DataProtection.CreateProtector(SecretValueConverter.PURPOSE).Unprotect(stored));
    }

    [Fact]
    public async Task EmptyPassword_IsStoredAsEmptyStringWithoutEncryption()
    {
        await SaveAsync(NewSource(Secret.Empty));

        Assert.Equal(string.Empty, await ReadRawPasswordColumnAsync());
    }

    [Fact]
    public async Task EmptyPassword_LoadsWithoutTheOriginalKeyRing()
    {
        OpcUaDataSource original = await SaveAsync(NewSource(Secret.Empty));

        await using AppDbContext db = _db.CreateContext(new EphemeralDataProtectionProvider());
        OpcUaDataSource loaded = await LoadAsync(db, original.Id);

        Assert.Same(Secret.Empty, loaded.Configuration.Password);
    }

    [Fact]
    public async Task Password_CannotBeReadWithADifferentKeyRing()
    {
        // Documents what losing the key ring means: stored secrets become unreadable.
        OpcUaDataSource original = await SaveAsync(NewSource(Secret.Create(PASSWORD).Value));

        await using AppDbContext db = _db.CreateContext(new EphemeralDataProtectionProvider());

        await Assert.ThrowsAnyAsync<CryptographicException>(() => LoadAsync(db, original.Id));
    }

    [Fact]
    public void ContextsWithTheSameProvider_ShareOneModel()
    {
        // CreateProtector returns a new protector per context; the model must still be built only once.
        using AppDbContext first = _db.CreateContext();
        using AppDbContext second = _db.CreateContext();

        Assert.Same(first.Model, second.Model);
    }

    [Fact]
    public void ContextsWithDifferentProviders_DoNotShareAModel()
    {
        using AppDbContext first = _db.CreateContext();
        using AppDbContext second = _db.CreateContext(new EphemeralDataProtectionProvider());

        Assert.NotSame(first.Model, second.Model);
    }

    [Fact]
    public async Task EverySecretProperty_HasTheEncryptingConverter()
    {
        await using AppDbContext db = _db.CreateContext();

        var secretProperties = db
            .Model.GetEntityTypes()
            .SelectMany(t => t.GetDeclaredProperties())
            .Where(p => p.ClrType == typeof(Secret))
            .ToList();

        Assert.NotEmpty(secretProperties);
        Assert.All(secretProperties, p => Assert.IsType<SecretValueConverter>(p.GetValueConverter()));
    }
}
