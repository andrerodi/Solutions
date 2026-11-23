using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Ardalis.Result;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using AndRod.Solutions.Base.Telemetry;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>The metrics the OPC UA connectors record against a real OPC UA server.</summary>
public sealed class MetricsTests : IAsyncLifetime
{
    private readonly TestClient _client = new();
    private TestOpcUaServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server = await TestOpcUaServer.StartAsync(cancellationToken: Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task ConnectAndRead_RecordsConnectReadAndReceivedDataPoints()
    {
        using MetricCollector<double> connect = Collect<double>("androd.opcua.session.connect.duration");
        using MetricCollector<double> read = Collect<double>("androd.opcua.read.duration");
        using MetricCollector<long> received = Collect<long>("androd.opcua.datapoints.received");
        using MetricCollector<int> sessions = Collect<int>("androd.opcua.sessions");
        OpcUaDataSource source = TestClient.CreateSource(
            _server,
            TestOpcUaServerOptions.Temperature,
            TestOpcUaServerOptions.Counter
        );
        await using IDataSourceConnector connector = await ConnectAsync(source);

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        CollectedMeasurement<double> connected = Assert.Single(connect.GetMeasurementSnapshot());
        Assert.False(connected.ContainsTags(MetricConventions.TAG_ERROR_TYPE));
        Assert.Equal(_server.EndpointUrl.ToString().TrimEnd('/'), ((string)connected.Tags[OpcUaMetrics.TAG_ENDPOINT]!).TrimEnd('/'));

        CollectedMeasurement<double> readMeasurement = Assert.Single(read.GetMeasurementSnapshot());
        Assert.Equal(source.Id.Value.ToString(), readMeasurement.Tags[OpcUaMetrics.TAG_SOURCE_ID]);
        Assert.False(readMeasurement.ContainsTags(MetricConventions.TAG_ERROR_TYPE));

        IReadOnlyList<CollectedMeasurement<long>> readPoints = received.GetMeasurementSnapshot();
        Assert.Equal(2, readPoints.Count);
        Assert.All(
            readPoints,
            m =>
            {
                Assert.Equal(OpcUaMetrics.MODE_READ, m.Tags[OpcUaMetrics.TAG_MODE]);
                Assert.Equal("good", m.Tags[OpcUaMetrics.TAG_QUALITY]);
            }
        );

        sessions.RecordObservableInstruments();
        Assert.Equal(1, sessions.LastMeasurement?.Value);
    }

    [Fact]
    public async Task Connect_NoServerListening_RecordsConnectWithErrorType()
    {
        using MetricCollector<double> connect = Collect<double>("androd.opcua.session.connect.duration");
        await _server.StopAsync();
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );

        using CancellationTokenSource timeout = TestWait.CreateTimeout();
        Result result = await connector.ConnectAsync(timeout.Token);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        CollectedMeasurement<double> measurement = Assert.Single(connect.GetMeasurementSnapshot());
        Assert.True(measurement.ContainsTags(MetricConventions.TAG_ERROR_TYPE));
    }

    [Fact]
    public async Task Subscribe_RecordsReceivedDataPointsAndRejectedItems()
    {
        using MetricCollector<long> received = Collect<long>("androd.opcua.datapoints.received");
        using MetricCollector<long> rejected = Collect<long>("androd.opcua.monitored_items.rejected");
        OpcUaDataSource source = TestClient.CreateSource(
            _server,
            [TestOpcUaServer.PathOf(TestOpcUaServerOptions.Temperature), TestOpcUaServer.PathOf("DoesNotExist")]
        );
        await using IDataSourceConnector connector = await ConnectAsync(source);
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);

        // In this order: the initial values of both variables can arrive in either order.
        await stream.FirstMatchAsync(p => p.Path == TestOpcUaServer.PathOf("DoesNotExist"), "for the missing node");
        _server.NodeManager.SetValue(TestOpcUaServerOptions.Temperature.Name, 30.0);
        await stream.FirstMatchAsync(p => Equals(p.Value, 30.0), "with the changed temperature");

        // Recorded right after the data point is handed to the reader, so it may trail it.
        using CancellationTokenSource timeout = TestWait.CreateTimeout();
        await rejected.WaitForMeasurementsAsync(1, TestWait.Timeout).WaitAsync(timeout.Token);
        await received.WaitForMeasurementsAsync(2, TestWait.Timeout).WaitAsync(timeout.Token);

        Assert.Equal(source.Id.Value.ToString(), rejected.LastMeasurement?.Tags[OpcUaMetrics.TAG_SOURCE_ID]);
        IReadOnlyList<CollectedMeasurement<long>> points = received.GetMeasurementSnapshot();
        Assert.All(points, m => Assert.Equal(OpcUaMetrics.MODE_SUBSCRIBE, m.Tags[OpcUaMetrics.TAG_MODE]));
        Assert.Contains(points, m => Equals(m.Tags[OpcUaMetrics.TAG_QUALITY], "good"));
        Assert.Contains(points, m => Equals(m.Tags[OpcUaMetrics.TAG_QUALITY], "bad"));
    }

    [Fact]
    public async Task Subscribe_ReportsAcceptedMonitoredItemsWhileSubscriptionRuns()
    {
        using MetricCollector<int> monitoredItems = Collect<int>("androd.opcua.monitored_items");
        OpcUaDataSource source = TestClient.CreateSource(
            _server,
            [
                TestOpcUaServer.PathOf(TestOpcUaServerOptions.Temperature),
                TestOpcUaServer.PathOf(TestOpcUaServerOptions.Counter),
                TestOpcUaServer.PathOf("DoesNotExist"),
            ]
        );
        await using IDataSourceConnector connector = await ConnectAsync(source);
        string sourceId = source.Id.Value.ToString();

        IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);

        try
        {
            await stream.FirstMatchAsync(p => p.Path == TestOpcUaServer.PathOf("DoesNotExist"), "for the missing node");

            // The rejected node is not counted; the other two are once the server created them.
            await TestWait.UntilAsync(
                () => ObserveMonitoredItems(monitoredItems, sourceId) == 2,
                "both existing variables are reported as monitored"
            );
        }
        finally
        {
            // Ending the enumeration deletes the subscription.
            await stream.DisposeAsync();
        }

        Assert.Null(ObserveMonitoredItems(monitoredItems, sourceId));
    }

    /// <summary>The value the gauge reports for <paramref name="sourceId"/> now, or <c>null</c> if it reports none.</summary>
    private static int? ObserveMonitoredItems(MetricCollector<int> collector, string sourceId)
    {
        collector.Clear();
        collector.RecordObservableInstruments();

        return collector
            .GetMeasurementSnapshot()
            .LastOrDefault(m => Equals(m.Tags[OpcUaMetrics.TAG_SOURCE_ID], sourceId))
            ?.Value;
    }

    private MetricCollector<T> Collect<T>(string instrumentName)
        where T : struct => new(_client.MeterFactory, OpcUaMetrics.METER_NAME, instrumentName);

    private async Task<IDataSourceConnector> ConnectAsync(OpcUaDataSource source)
    {
        IDataSourceConnector connector = _client.CreateConnector(source);
        Result result = await connector.ConnectAsync(Ct);
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));

        return connector;
    }
}