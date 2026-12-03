using AndRod.Solutions.Base.Domain.Events;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Persistence.Events;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class DomainEventDispatchTests : IDisposable
{
    private const string PATH_1 = "opc.ua://plc-01.local:4840/ns2/Line1/Temperature";
    private const string PATH_2 = "opc.ua://plc-01.local:4840/ns2/Line1/Pressure";
    private const string PATH_3 = "opc.ua://plc-01.local:4840/ns2/Line1/Flow";

    private readonly SqliteDb _db = new();
    private readonly FakeLogger<DomainEventDispatchInterceptor> _logger = new();
    private readonly ServiceCollection _services = new();
    private readonly List<IServiceScope> _scopes = [];
    private readonly DataSourceId _id;
    private ServiceProvider? _provider;

    // What the default recording handlers received, in order.
    private readonly List<object> _published = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public DomainEventDispatchTests()
    {
        OpcUaDataSource source = CreateSource("Line 1");
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_1));
        _id = source.Id;

        // Seeded without the interceptor, so the seed's own event is never recorded.
        using (AppDbContext db = _db.CreateContext())
        {
            db.Add(source);
            db.SaveChanges();
        }

        // As in production: one interceptor and one context per scope.
        _services.AddSingleton<ILogger<DomainEventDispatchInterceptor>>(_logger);
        _services.AddScoped<DomainEventDispatchInterceptor>();
        _services.AddScoped(sp => _db.CreateContext(sp.GetRequiredService<DomainEventDispatchInterceptor>()));
        Handle<DataSourceVariableAddedDomainEvent>(Record);
        Handle<DataSourceVariableRemovedDomainEvent>(Record);
    }

    public void Dispose()
    {
        _scopes.ForEach(s => s.Dispose());
        _provider?.Dispose();
        _db.Dispose();
    }

    private static OpcUaDataSource CreateSource(string name) =>
        OpcUaDataSource.Create(
            name,
            OpcUaDataSourceConfiguration.Create(
                new Uri("opc.tcp://plc-01.local:4840"),
                "Basic256Sha256",
                "operator",
                Secret.Create("s3cret").Value
            )
        );

    private ValueTask Record(object domainEvent, IServiceProvider _)
    {
        _published.Add(domainEvent);
        return ValueTask.CompletedTask;
    }

    /// <summary>Registers one more handler for <typeparamref name="TEvent"/>; it gets the provider of its scope.</summary>
    private void Handle<TEvent>(Func<TEvent, IServiceProvider, ValueTask> handle)
        where TEvent : IDomainEvent =>
        _services.AddScoped<INotificationHandler<TEvent>>(sp => new DelegateHandler<TEvent>(sp, handle));

    /// <summary>The context of a new request scope.</summary>
    private AppDbContext CreateContext()
    {
        _provider ??= _services.BuildServiceProvider(validateScopes: true);
        IServiceScope scope = _provider.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<AppDbContext>();
    }

    private OpcUaDataSource Load(AppDbContext db) => (OpcUaDataSource)db.DataSources.Single(x => x.Id == _id);

    private static OpcUaDataSourceVariable AddVariable(OpcUaDataSource source, string path)
    {
        OpcUaDataSourceVariable variable = OpcUaDataSourceVariable.Create(path);
        source.AddVariableEndpoint(variable);
        return variable;
    }

    private IEnumerable<FakeLogRecord> Errors() =>
        _logger.Collector.GetSnapshot().Where(r => r.Level == LogLevel.Error);

    [Fact]
    public async Task Commit_PublishesAfterCommitNotBefore()
    {
        AppDbContext db = CreateContext();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);
        OpcUaDataSourceVariable variable = AddVariable(Load(db), PATH_2);

        await db.SaveChangesAsync(Ct);
        Assert.Empty(_published);

        await transaction.CommitAsync(Ct);
        DataSourceVariableAddedDomainEvent added = Assert.IsType<DataSourceVariableAddedDomainEvent>(
            Assert.Single(_published)
        );
        Assert.Equal(_id, added.SourceId);
        Assert.Equal(variable.Id, added.VariableId);
    }

    [Fact]
    public async Task Rollback_PublishesNothing()
    {
        AppDbContext db = CreateContext();
        await using (IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            AddVariable(Load(db), PATH_2);
            await db.SaveChangesAsync(Ct);
            await transaction.RollbackAsync(Ct);
        }

        await using (IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            await transaction.CommitAsync(Ct);
        }

        Assert.Empty(_published);
    }

    [Fact]
    public async Task DisposedUncommittedTransaction_EventsNotPublishedByLaterCommit()
    {
        AppDbContext db = CreateContext();
        await using (await db.Database.BeginTransactionAsync(Ct))
        {
            AddVariable(Load(db), PATH_2);
            await db.SaveChangesAsync(Ct);
            // Disposed without commit or rollback, as TransactionBehavior does when the handler throws.
        }

        db.ChangeTracker.Clear();
        await using (IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            await transaction.CommitAsync(Ct);
        }

        Assert.Empty(_published);
    }

    [Fact]
    public async Task NoTransaction_PublishesRightAfterSave()
    {
        AppDbContext db = CreateContext();
        AddVariable(Load(db), PATH_2);

        await db.SaveChangesAsync(Ct);

        Assert.IsType<DataSourceVariableAddedDomainEvent>(Assert.Single(_published));
    }

    [Fact]
    public async Task FailedSave_EventsNotPublishedByLaterCommit()
    {
        AppDbContext db = CreateContext();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);

        OpcUaDataSource stale = Load(db);
        AddVariable(stale, PATH_2);
        db.ExpectVersion(stale, 99);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync(Ct));

        db.ChangeTracker.Clear();
        OpcUaDataSourceVariable second = AddVariable(Load(db), PATH_3);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        DataSourceVariableAddedDomainEvent added = Assert.IsType<DataSourceVariableAddedDomainEvent>(
            Assert.Single(_published)
        );
        Assert.Equal(second.Id, added.VariableId);
    }

    [Fact]
    public async Task DeletedAggregate_EventsStillPublished()
    {
        AppDbContext db = CreateContext();
        OpcUaDataSource source = Load(db);
        source.RemoveVariableEndpoint((OpcUaDataSourceVariable)source.VariableEndpoints.Single());
        db.Remove(source);

        await db.SaveChangesAsync(Ct);

        Assert.IsType<DataSourceVariableRemovedDomainEvent>(Assert.Single(_published));
    }

    [Fact]
    public async Task OrderIsPreserved()
    {
        AppDbContext db = CreateContext();
        OpcUaDataSource source = Load(db);
        OpcUaDataSourceVariable first = AddVariable(source, PATH_2);
        OpcUaDataSourceVariable second = AddVariable(source, PATH_3);

        await db.SaveChangesAsync(Ct);

        Assert.Equal(
            [first.Id, second.Id],
            _published.Cast<DataSourceVariableAddedDomainEvent>().Select(e => e.VariableId)
        );
    }

    [Fact]
    public async Task ThrowingHandler_IsLoggedAndOtherHandlersStillRun()
    {
        InvalidOperationException failure = new("handler failed");
        List<object> after = [];
        Handle<DataSourceVariableAddedDomainEvent>((_, _) => throw failure);
        Handle<DataSourceVariableAddedDomainEvent>(
            (e, _) =>
            {
                after.Add(e);
                return ValueTask.CompletedTask;
            }
        );

        AppDbContext db = CreateContext();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);
        OpcUaDataSource source = Load(db);
        AddVariable(source, PATH_2);
        AddVariable(source, PATH_3);
        await db.SaveChangesAsync(Ct);

        await transaction.CommitAsync(Ct);

        Assert.Equal(2, _published.Count);
        Assert.Equal(2, after.Count);
        Assert.Equal(2, Errors().Count());
        Assert.All(Errors(), r => Assert.Same(failure, r.Exception));
    }

    [Fact]
    public async Task EachHandlerRunsInItsOwnScope()
    {
        List<AppDbContext> contexts = [];
        for (int i = 0; i < 2; i++)
        {
            Handle<DataSourceVariableAddedDomainEvent>(
                (_, sp) =>
                {
                    contexts.Add(sp.GetRequiredService<AppDbContext>());
                    return ValueTask.CompletedTask;
                }
            );
        }

        AppDbContext db = CreateContext();
        AddVariable(Load(db), PATH_2);
        await db.SaveChangesAsync(Ct);

        Assert.Equal(2, contexts.Count);
        Assert.NotSame(contexts[0], contexts[1]);
        Assert.DoesNotContain(db, contexts);
    }

    [Fact]
    public async Task HandlerThatSaves_InsideCommittedTransaction_ChangeIsStored()
    {
        Handle<DataSourceVariableAddedDomainEvent>(
            async (e, sp) =>
            {
                AppDbContext handlerDb = sp.GetRequiredService<AppDbContext>();
                DataSource source = await handlerDb.DataSources.SingleAsync(x => x.Id == e.SourceId);
                source.Rename("Renamed by handler");
                await handlerDb.SaveChangesAsync();
            }
        );

        AppDbContext db = CreateContext();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);
        AddVariable(Load(db), PATH_2);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.Empty(Errors());
        await using AppDbContext check = _db.CreateContext();
        Assert.Equal("Renamed by handler", Load(check).Name);
    }

    [Fact]
    public async Task TwoHandlersThatSave_BothChangesStored()
    {
        Handle<DataSourceVariableAddedDomainEvent>(
            async (e, sp) =>
            {
                AppDbContext handlerDb = sp.GetRequiredService<AppDbContext>();
                (await handlerDb.DataSources.SingleAsync(x => x.Id == e.SourceId)).Rename("Renamed by handler");
                await handlerDb.SaveChangesAsync();
            }
        );
        Handle<DataSourceVariableAddedDomainEvent>(
            async (_, sp) =>
            {
                AppDbContext handlerDb = sp.GetRequiredService<AppDbContext>();
                handlerDb.Add(CreateSource("Line 2"));
                await handlerDb.SaveChangesAsync();
            }
        );

        AppDbContext db = CreateContext();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);
        AddVariable(Load(db), PATH_2);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.Empty(Errors());
        await using AppDbContext check = _db.CreateContext();
        Assert.Equal(["Line 2", "Renamed by handler"], check.DataSources.Select(x => x.Name).OrderBy(n => n).ToList());
    }

    [Fact]
    public async Task HandlerThatRaisesEvents_TheyArePublishedToo()
    {
        Handle<DataSourceVariableAddedDomainEvent>(
            async (e, sp) =>
            {
                AppDbContext handlerDb = sp.GetRequiredService<AppDbContext>();
                OpcUaDataSource source = Load(handlerDb);
                if (source.VariableEndpoints.Any(v => v.Path == PATH_3))
                {
                    return;
                }

                AddVariable(source, PATH_3);
                await handlerDb.SaveChangesAsync();
            }
        );

        AppDbContext db = CreateContext();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);
        OpcUaDataSourceVariable first = AddVariable(Load(db), PATH_2);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.Empty(Errors());
        Assert.Equal(2, _published.Count);
        Assert.Contains(_published, e => e is DataSourceVariableAddedDomainEvent a && a.VariableId == first.Id);
    }

    [Fact]
    public void SyncSaveChanges_PublishesToo()
    {
        AppDbContext db = CreateContext();
        AddVariable(Load(db), PATH_2);

        db.SaveChanges();

        Assert.IsType<DataSourceVariableAddedDomainEvent>(Assert.Single(_published));
    }

    private sealed class DelegateHandler<TEvent>(
        IServiceProvider services,
        Func<TEvent, IServiceProvider, ValueTask> handle
    ) : INotificationHandler<TEvent>
        where TEvent : IDomainEvent
    {
        public ValueTask Handle(TEvent notification, CancellationToken cancellationToken) =>
            handle(notification, services);
    }
}
