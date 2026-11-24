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

/// <summary>The whole route from the PLC to data points through the connector, read-only.</summary>
public sealed class RouteTests : IAsyncLifetime
{
    private const string LIFE_BIT = "dbD_GlobalSettings.LifeBit";
    private const string STRUCTURE = "dbD_GlobalSettings";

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
    public async Task Route_LifeBitChanges_ArriveAsDataPoints()
    {
        S7PlusDataSource source = S7PlusDataSource.Create(
            "Route",
            S7PlusDataSourceConfiguration.Create(
                TestPlc.Host,
                S7PlusSecurityMode.Auto,
                "",
                Secret.Empty,
                TimeSpan.FromMilliseconds(100),
                TimeSpan.FromMilliseconds(500)
            )
        );
        source.AddVariableEndpoint(S7PlusDataSourceVariable.Create(LIFE_BIT));
        source.AddVariableEndpoint(S7PlusDataSourceVariable.Create(STRUCTURE));

        await using IDataSourceConnector connector = _factory.Create(source);
        Assert.True((await connector.ConnectAsync(Ct)).IsSuccess);

        List<DataPoint> points = [];
        using CancellationTokenSource window = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        window.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            await foreach (DataPoint point in connector.SubscribeAsync(window.Token))
            {
                points.Add(point);
            }
        }
        catch (OperationCanceledException) when (window.IsCancellationRequested && !Ct.IsCancellationRequested) { }

        List<bool> lifeBit = [.. points.Where(p => p.Path == LIFE_BIT).Select(p => Assert.IsType<bool>(p.Value))];
        Assert.True(lifeBit.Count >= 2, $"Expected at least 2 LifeBit points, got {lifeBit.Count}.");
        Assert.All(lifeBit.Zip(lifeBit.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));

        Dictionary<string, object?>[] structures =
        [
            .. points.Where(p => p.Path == STRUCTURE).Select(p => Assert.IsType<Dictionary<string, object?>>(p.Value)),
        ];
        Assert.NotEmpty(structures);
        Assert.Contains(structures, s => s.ContainsKey("LifeBit"));

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);
        Assert.True(health.Status == HealthStatus.Healthy, $"{health.Status}: {health.Description}");
    }
}
