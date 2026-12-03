using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Persistence.Events;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class DomainEventDispatchTests : IDisposable
{
    private const string PATH_1 = "opc.ua://plc-01.local:4840/ns2/Line1/Temperature";
    private const string PATH_2 = "opc.ua://plc-01.local:4840/ns2/Line1/Pressure";
    private const string PATH_3 = "opc.ua://plc-01.local:4840/ns2/Line1/Flow";

    private readonly SqliteDb _db = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeLogger<DomainEventDispatchInterceptor> _logger = new();
    private readonly DataSourceId _id;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public DomainEventDispatchTests()
    {
        OpcUaDataSource source = OpcUaDataSource.Create(
            "Line 1",
            OpcUaDataSourceConfiguration.Create(
                new Uri("opc.tcp://plc-01.local:4840"),
                "Basic256Sha256",
                "operator",
                Secret.Create("s3cret").Value
            )
        );
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_1));
        _id = source.Id;

        // Seeded without the interceptor, so the seed's own event is never recorded.
        using AppDbContext db = _db.CreateContext();
        db.Add(source);
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private AppDbContext CreateContext() => _db.CreateContext(new DomainEventDispatchInterceptor(_publisher, _logger));

    private OpcUaDataSource Load(AppDbContext db) => (OpcUaDataSource)db.DataSources.Single(x => x.Id == _id);

    private static OpcUaDataSourceVariable AddVariable(OpcUaDataSource source, string path)
    {
        OpcUaDataSourceVariable variable = OpcUaDataSourceVariable.Create(path);
        source.AddVariableEndpoint(variable);
        return variable;
    }

    [Fact]
    public async Task Commit_PublishesAfterCommitNotBefore()
    {
        await using AppDbContext db = CreateContext();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);
        OpcUaDataSourceVariable variable = AddVariable(Load(db), PATH_2);

        await db.SaveChangesAsync(Ct);
        Assert.Empty(_publisher.Published);

        await transaction.CommitAsync(Ct);
        DataSourceVariableAddedDomainEvent added = Assert.IsType<DataSourceVariableAddedDomainEvent>(
            Assert.Single(_publisher.Published)
        );
        Assert.Equal(_id, added.SourceId);
        Assert.Equal(variable.Id, added.VariableId);
    }

    [Fact]
    public async Task Rollback_PublishesNothing()
    {
        await using AppDbContext db = CreateContext();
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

        Assert.Empty(_publisher.Published);
    }

    [Fact]
    public async Task DisposedUncommittedTransaction_EventsNotPublishedByLaterCommit()
    {
        await using AppDbContext db = CreateContext();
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

        Assert.Empty(_publisher.Published);
    }

    [Fact]
    public async Task NoTransaction_PublishesRightAfterSave()
    {
        await using AppDbContext db = CreateContext();
        AddVariable(Load(db), PATH_2);

        await db.SaveChangesAsync(Ct);

        Assert.IsType<DataSourceVariableAddedDomainEvent>(Assert.Single(_publisher.Published));
    }

    [Fact]
    public async Task FailedSave_EventsNotPublishedByLaterCommit()
    {
        await using AppDbContext db = CreateContext();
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
            Assert.Single(_publisher.Published)
        );
        Assert.Equal(second.Id, added.VariableId);
    }

    [Fact]
    public async Task DeletedAggregate_EventsStillPublished()
    {
        await using AppDbContext db = CreateContext();
        OpcUaDataSource source = Load(db);
        source.RemoveVariableEndpoint((OpcUaDataSourceVariable)source.VariableEndpoints.Single());
        db.Remove(source);

        await db.SaveChangesAsync(Ct);

        Assert.IsType<DataSourceVariableRemovedDomainEvent>(Assert.Single(_publisher.Published));
    }

    [Fact]
    public async Task OrderIsPreserved()
    {
        await using AppDbContext db = CreateContext();
        OpcUaDataSource source = Load(db);
        OpcUaDataSourceVariable first = AddVariable(source, PATH_2);
        OpcUaDataSourceVariable second = AddVariable(source, PATH_3);

        await db.SaveChangesAsync(Ct);

        Assert.Equal(
            [first.Id, second.Id],
            _publisher.Published.Cast<DataSourceVariableAddedDomainEvent>().Select(e => e.VariableId)
        );
    }

    [Fact]
    public async Task ThrowingHandler_IsLoggedAndOthersStillPublished()
    {
        InvalidOperationException failure = new("handler failed");
        _publisher.OnPublish = (_, index) => index == 0 ? throw failure : ValueTask.CompletedTask;

        await using AppDbContext db = CreateContext();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);
        OpcUaDataSource source = Load(db);
        AddVariable(source, PATH_2);
        OpcUaDataSourceVariable second = AddVariable(source, PATH_3);
        await db.SaveChangesAsync(Ct);

        await transaction.CommitAsync(Ct);

        DataSourceVariableAddedDomainEvent published = Assert.IsType<DataSourceVariableAddedDomainEvent>(
            Assert.Single(_publisher.Published)
        );
        Assert.Equal(second.Id, published.VariableId);
        FakeLogRecord error = Assert.Single(_logger.Collector.GetSnapshot(), r => r.Level == LogLevel.Error);
        Assert.Same(failure, error.Exception);
    }

    [Fact]
    public async Task HandlerThatSaves_DoesNotRepublish()
    {
        await using AppDbContext db = CreateContext();
        OpcUaDataSource source = Load(db);
        _publisher.OnPublish = (_, index) =>
        {
            if (index == 0)
            {
                AddVariable(source, PATH_3);
                db.SaveChanges();
            }

            return ValueTask.CompletedTask;
        };
        OpcUaDataSourceVariable first = AddVariable(source, PATH_2);

        await db.SaveChangesAsync(Ct);

        // Recorded in completion order: the nested event finishes before the handler of the first returns.
        Assert.Equal(2, _publisher.Published.Count);
        Assert.Contains(_publisher.Published, e =>
            e is DataSourceVariableAddedDomainEvent a && a.VariableId == first.Id
        );
    }

    [Fact]
    public void SyncSaveChanges_PublishesToo()
    {
        using AppDbContext db = CreateContext();
        AddVariable(Load(db), PATH_2);

        db.SaveChanges();

        Assert.IsType<DataSourceVariableAddedDomainEvent>(Assert.Single(_publisher.Published));
    }

    /// <summary>Records notifications that were published without throwing; <see cref="OnPublish"/> sees the call index.</summary>
    private sealed class RecordingPublisher : IPublisher
    {
        private int _calls;

        public List<object> Published { get; } = [];

        public Func<object, int, ValueTask> OnPublish { get; set; } = (_, _) => ValueTask.CompletedTask;

        public async ValueTask Publish(object notification, CancellationToken cancellationToken = default)
        {
            await OnPublish(notification, _calls++);
            Published.Add(notification);
        }

        public ValueTask Publish<TNotification>(
            TNotification notification,
            CancellationToken cancellationToken = default
        )
            where TNotification : INotification => Publish((object)notification, cancellationToken);
    }
}
