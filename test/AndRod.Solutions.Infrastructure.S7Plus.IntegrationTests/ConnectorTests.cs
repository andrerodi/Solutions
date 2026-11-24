using System.Diagnostics.Metrics;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;

namespace AndRod.Solutions.Infrastructure.S7Plus.IntegrationTests;

/// <summary>The connector, pool and poller against the real PLC, read-only.</summary>
public sealed class ConnectorTests : IAsyncLifetime
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private S7PlusPollerPool _pool = null!;
    private S7PlusDataSourceConnectorFactory _factory = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await TestPlc.SkipIfUnreachableAsync();

        _pool = new S7PlusPollerPool(
            new S7PlusMetrics(_services.GetRequiredService<IMeterFactory>()),
            TimeProvider.System,
            NullLoggerFactory.Instance
        );
        _factory = new S7PlusDataSourceConnectorFactory(_pool, TimeProvider.System, NullLoggerFactory.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        if (_pool is not null)
        {
            await _pool.DisposeAsync();
        }

        await _services.DisposeAsync();
    }

    [Fact]
    public async Task Subscribe_RealPlc_FirstValuesArrive()
    {
        S7PlusDataSource source = Source("dbD_GlobalSettings.LifeBit", "dbD_GlobalSettings");
        await using IDataSourceConnector connector = _factory.Create(source);
        Assert.True((await connector.ConnectAsync(Ct)).IsSuccess);

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        List<DataPoint> points = [];

        await foreach (DataPoint point in connector.SubscribeAsync(timeout.Token))
        {
            points.Add(point);

            if (points.Count == 2)
            {
                break;
            }
        }

        Assert.Equal(["dbD_GlobalSettings.LifeBit", "dbD_GlobalSettings"], points.Select(p => p.Path));
        Assert.All(points, p => Assert.Equal(DataQuality.Good, p.Quality));
        Assert.IsType<bool>(points[0].Value);
        Assert.IsType<Dictionary<string, object?>>(points[1].Value);
    }

    [Fact]
    public async Task CheckHealth_RealPlc_Healthy()
    {
        S7PlusDataSource source = Source("dbD_GlobalSettings.LifeBit");
        await using IDataSourceConnector route = _factory.Create(source);
        await route.ConnectAsync(Ct);
        await using IAsyncEnumerator<DataPoint> points = route.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await points.MoveNextAsync());

        // As the partner health check does: a separate connector that joins the poller without subscribing.
        await using IDataSourceConnector health = _factory.Create(source);
        Assert.True((await health.ConnectAsync(Ct)).IsSuccess);
        HealthCheckResult result = await health.CheckHealthAsync(Ct);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(2, _pool.LeaseCount(S7PlusPlcKey.From(source.Configuration)));
    }

    private static S7PlusDataSource Source(params string[] paths)
    {
        S7PlusDataSource source = S7PlusDataSource.Create(
            "Integration",
            S7PlusDataSourceConfiguration.Create(
                TestPlc.Host,
                S7PlusSecurityMode.Auto,
                "",
                Secret.Empty,
                TimeSpan.FromMilliseconds(500),
                TimeSpan.FromSeconds(2)
            )
        );

        foreach (string path in paths)
        {
            source.AddVariableEndpoint(S7PlusDataSourceVariable.Create(path));
        }

        return source;
    }
}
