using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>Subscribing to the variables of a real OPC UA server.</summary>
public sealed class SubscribeTests : IAsyncLifetime
{
    private static readonly string Temperature = TestOpcUaServerOptions.Temperature.Name;
    private static readonly string Counter = TestOpcUaServerOptions.Counter.Name;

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
    public async Task SubscribeAsync_YieldsInitialValueOfEveryVariable()
    {
        OpcUaDataSource source = TestClient.CreateSource(
            _server,
            TestOpcUaServerOptions.Temperature,
            TestOpcUaServerOptions.State
        );
        await using IDataSourceConnector connector = await ConnectAsync(source);
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);

        DataPoint temperature = await stream.FirstMatchAsync(
            p => p.Path == TestOpcUaServer.PathOf(Temperature),
            "for Temperature"
        );
        DataPoint state = await stream.FirstMatchAsync(
            p => p.Path == TestOpcUaServer.PathOf(TestOpcUaServerOptions.State),
            "for State"
        );

        Assert.Equal(21.5, temperature.Value);
        Assert.Equal(DataQuality.Good, temperature.Quality);
        Assert.Equal(source.Id, temperature.SourceId);
        Assert.Equal("Idle", state.Value);
    }

    [Fact]
    public async Task SubscribeAsync_YieldsValuesChangedOnServer()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Counter)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(p => Equals(p.Value, 0), "with the initial value 0");

        for (int value = 1; value <= 3; value++)
        {
            _server.NodeManager.SetValue(Counter, value);
            int expected = value;

            await stream.FirstMatchAsync(p => Equals(p.Value, expected), $"with value {expected}");
        }
    }

    [Fact]
    public async Task SubscribeAsync_StatusChangeOnServer_YieldsQuality()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(p => p.Quality == DataQuality.Good, "with Good quality");

        _server.NodeManager.SetValue(Temperature, 21.5, StatusCodes.BadSensorFailure);

        await stream.FirstMatchAsync(p => p.Quality == DataQuality.Bad, "with Bad quality");
    }

    [Fact]
    public async Task SubscribeAsync_Object_YieldsAllItsVariablesAsOneStructure()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, [TestOpcUaServer.FolderPath])
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);

        DataPoint machine = await stream.FirstMatchAsync(
            p => p.Path == TestOpcUaServer.FolderPath && p.Quality == DataQuality.Good,
            "for the Machine1 object with a value for every variable"
        );

        Dictionary<string, object?> value = Assert.IsType<Dictionary<string, object?>>(machine.Value);
        Assert.Equal(["Temperature", "Running", "Counter", "State", "Setpoints"], value.Keys);
        Assert.Equal(21.5, value["Temperature"]);
        Assert.Equal(true, value["Running"]);
        Assert.Equal(0, value["Counter"]);
        Assert.Equal("Idle", value["State"]);
        Assert.Equal(new[] { 1.5, 2.5, 3.5 }, value["Setpoints"]);
    }

    [Fact]
    public async Task SubscribeAsync_Object_VariableChangedOnServer_YieldsWholeStructureAgain()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, [TestOpcUaServer.FolderPath])
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(p => p.Quality == DataQuality.Good, "with the initial values");

        _server.NodeManager.SetValue(Counter, 7);

        DataPoint changed = await stream.FirstMatchAsync(
            p => p.Value is Dictionary<string, object?> v && Equals(v["Counter"], 7),
            "with the changed counter"
        );
        Dictionary<string, object?> value = (Dictionary<string, object?>)changed.Value!;
        // The unchanged variables are still part of it.
        Assert.Equal(21.5, value["Temperature"]);
        Assert.Equal("Idle", value["State"]);
    }

    [Fact]
    public async Task SubscribeAsync_UnknownNode_YieldsBadDataPoint()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(
                _server,
                [TestOpcUaServer.PathOf("DoesNotExist"), TestOpcUaServer.PathOf(Temperature)]
            )
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);

        DataPoint missing = await stream.FirstMatchAsync(
            p => p.Path == TestOpcUaServer.PathOf("DoesNotExist"),
            "for the unknown node"
        );

        Assert.Equal(DataQuality.Bad, missing.Quality);
        // The other variable is still monitored.
        _server.NodeManager.SetValue(Temperature, 30.0);
        await stream.FirstMatchAsync(p => Equals(p.Value, 30.0), "with the changed temperature");
    }

    [Fact]
    public async Task SubscribeAsync_EndsWhenDisconnected_AndDeletesSubscriptionOnServer()
    {
        IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(_ => true, "at all");
        Assert.Equal(1, _server.NodeManager.DataSourceSubscriptionCount);

        await connector.DisconnectAsync(Ct);

        Assert.False(await stream.MoveNextAsync().AsTask().WaitAsync(TestWait.Timeout, Ct));
        await TestWait.UntilAsync(
            () => _server.NodeManager.DataSourceSubscriptionCount == 0,
            "the server deleted the subscription"
        );
        await connector.DisposeAsync();
    }

    [Fact]
    public async Task SubscribeAsync_EnumerationCancelled_DeletesSubscriptionOnServer()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await foreach (DataPoint _ in connector.SubscribeAsync(stop.Token))
        {
            break;
        }

        await TestWait.UntilAsync(
            () => _server.NodeManager.DataSourceSubscriptionCount == 0,
            "the server deleted the subscription"
        );
        // The connector stays connected and can subscribe again.
        Assert.True(connector.IsConnected);
        await using IAsyncEnumerator<DataPoint> again = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await again.FirstMatchAsync(_ => true, "after subscribing again");
    }

    [Fact]
    public async Task SubscribeAsync_Twice_Throws()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);

        Assert.Throws<InvalidOperationException>(() => connector.SubscribeAsync(Ct));
    }

    [Fact]
    public async Task SubscribeAsync_NotConnected_Throws()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );

        Assert.Throws<InvalidOperationException>(() => connector.SubscribeAsync(Ct));
    }

    private async Task<IDataSourceConnector> ConnectAsync(OpcUaDataSource source)
    {
        IDataSourceConnector connector = _client.CreateConnector(source);
        Ardalis.Result.Result result = await connector.ConnectAsync(Ct);
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));

        return connector;
    }
}
