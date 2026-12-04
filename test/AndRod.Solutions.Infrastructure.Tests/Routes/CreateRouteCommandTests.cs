using AndRod.Solutions.Application.DependencyInjection;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Application.Routes.CreateRoute;
using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.DependencyInjection;
using AndRod.Solutions.Domain.Routes;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Tests.Persistence;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.Tests.Routes;

/// <summary>
/// Sends the command through the real mediator (so the validation pipeline is included) against a
/// real SQLite database.
/// </summary>
public sealed class CreateRouteCommandTests : IAsyncDisposable
{
    private readonly SqliteDb _db = new();
    private readonly ServiceProvider _provider;
    private readonly DataSourceId _sourceId;
    private readonly DataTargetId _targetId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public CreateRouteCommandTests()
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
        MqttDataTarget target = MqttDataTarget.Create(
            "Mqtt Broker",
            MqttDataTargetConfiguration.Create(
                new Uri("mqtt://broker.local"),
                [MqttTopicLevel.Literal("plant"), MqttTopicLevel.VariableId]
            )
        );
        _sourceId = source.Id;
        _targetId = target.Id;

        using (AppDbContext db = _db.CreateContext())
        {
            db.AddRange(source, target);
            db.SaveChanges();
        }

        ServiceCollection services = new();
        services.AddLogging().AddBase().AddDomainServices().AddApplicationServices();
        services.AddScoped(_ => _db.CreateContext());
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        _provider = services.BuildServiceProvider(validateScopes: true);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        _db.Dispose();
    }

    private async Task<Result<RouteId>> SendAsync(CreateRouteCommand command)
    {
        await using AsyncServiceScope scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(command, Ct);
    }

    [Fact]
    public async Task ValidCommand_StoresRouteAndReturnsItsId()
    {
        Result<RouteId> result = await SendAsync(new("Line 1 to broker", [_sourceId], [_targetId]));

        Assert.True(result.IsSuccess);
        await using AppDbContext db = _db.CreateContext();
        Route stored = await db.Routes.SingleAsync(r => r.Id == result.Value, Ct);
        Assert.Equal("Line 1 to broker", stored.Name);
        Assert.Equal([_sourceId], stored.Sources.Select(x => x.SourceId));
        Assert.Equal([_targetId], stored.Targets.Select(t => t.TargetId));
    }

    [Fact]
    public async Task InvalidCommand_IsRejectedByPipeline()
    {
        Result<RouteId> result = await SendAsync(new("", [_sourceId], []));

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Contains(result.ValidationErrors, e => e.ErrorMessage == "Route name must not be empty.");
        Assert.Contains(result.ValidationErrors, e => e.ErrorMessage == "Route must have at least one target.");
    }

    [Fact]
    public async Task NameRejectedByDomainValidator_ReturnsInvalidAndStoresNothing()
    {
        Result<RouteId> result = await SendAsync(new("ab", [_sourceId], [_targetId]));

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Contains(result.ValidationErrors, e =>
            e.ErrorMessage == "Route name must be at least 3 characters long."
        );
        await using AppDbContext db = _db.CreateContext();
        Assert.False(await db.Routes.AnyAsync(Ct));
    }

    [Fact]
    public async Task ExistingName_ReturnsConflict()
    {
        await SendAsync(new("Line 1 to broker", [_sourceId], [_targetId]));

        Result<RouteId> result = await SendAsync(new("Line 1 to broker", [_sourceId], [_targetId]));

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task NameTakenConcurrently_ReturnsConflict()
    {
        // Another request inserts the same name after the handler's check, right before its own insert. The
        // in-memory database has one connection, so it writes inside the command's transaction.
        await using AppDbContext db = _db.CreateContext(
            new BeforeSaveInterceptor(context =>
            {
                using AppDbContext other = _db.CreateContext();
                other.Database.UseTransaction(context.Database.CurrentTransaction?.GetDbTransaction());
                other.Routes.Add(Route.Create("Line 1 to broker", [_sourceId], [_targetId]));
                other.SaveChanges();
            })
        );
        ServiceCollection services = new();
        services.AddLogging().AddBase().AddDomainServices().AddApplicationServices();
        services.AddScoped<IAppDbContext>(_ => db);
        await using ServiceProvider provider = services.BuildServiceProvider();

        Result<RouteId> result = await provider
            .GetRequiredService<IMediator>()
            .Send(new CreateRouteCommand("Line 1 to broker", [_sourceId], [_targetId]), Ct);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    /// <summary>Runs <paramref name="action"/> once, with the saving context, before the first save.</summary>
    private sealed class BeforeSaveInterceptor(Action<DbContext> action) : SaveChangesInterceptor
    {
        private Action<DbContext>? _action = action;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            Interlocked.Exchange(ref _action, null)?.Invoke(eventData.Context!);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task UnknownSource_ReturnsNotFound()
    {
        Result<RouteId> result = await SendAsync(new("Line 1", [DataSourceId.New()], [_targetId]));

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task UnknownTarget_ReturnsNotFoundNamingOnlyThatTarget()
    {
        DataTargetId missing = DataTargetId.New();

        Result<RouteId> result = await SendAsync(new("Line 1", [_sourceId], [_targetId, missing, missing]));

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Equal([$"Data target '{missing}' does not exist."], result.Errors);
    }

    [Fact]
    public async Task UnknownSources_ReturnsNotFoundNamingEach()
    {
        DataSourceId first = DataSourceId.New();
        DataSourceId second = DataSourceId.New();

        Result<RouteId> result = await SendAsync(new("Line 1", [first, second, first], [_targetId]));

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Equal(
            [$"Data source '{first}' does not exist.", $"Data source '{second}' does not exist."],
            result.Errors
        );
    }
}
