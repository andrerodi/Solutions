using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Ardalis.Result;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>Connecting to and reading from a real OPC UA server.</summary>
public sealed class ConnectAndReadTests : IAsyncLifetime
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
    public async Task ConnectAsync_ReachableServer_Succeeds()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );

        Result result = await connector.ConnectAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.True(connector.IsConnected);
        Assert.Equal(1, _client.OpcUaClient.SessionCount);
    }

    [Fact]
    public async Task ConnectAsync_NoServerListening_IsUnavailable()
    {
        await _server.StopAsync();
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );

        // Bounded, so a connect that keeps retrying fails the test instead of hanging the run.
        using CancellationTokenSource timeout = TestWait.CreateTimeout();
        Result result;

        try
        {
            result = await connector.ConnectAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (TestWait.TimedOut(timeout))
        {
            Assert.Fail(
                $"ConnectAsync did not return within {TestWait.Timeout.TotalSeconds:0}s for a server that is not "
                    + "listening; IDataSourceConnector.ConnectAsync should report it as Unavailable."
            );
            return;
        }

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        Assert.False(connector.IsConnected);
        Assert.Equal(0, _client.OpcUaClient.SessionCount);
    }

    [Fact]
    public async Task ReadAsync_ReturnsCurrentValuesAsPlainTypes()
    {
        OpcUaDataSource source = TestClient.CreateSource(
            _server,
            TestOpcUaServerOptions.Temperature,
            TestOpcUaServerOptions.Running,
            TestOpcUaServerOptions.Counter,
            TestOpcUaServerOptions.State,
            TestOpcUaServerOptions.Setpoints
        );
        await using IDataSourceConnector connector = _client.CreateConnector(source);
        await connector.ConnectAsync(Ct);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        IReadOnlyList<DataPoint> points = result.Value;
        Assert.Equal(5, points.Count);
        Assert.All(points, p => Assert.Equal(DataQuality.Good, p.Quality));
        Assert.All(points, p => Assert.Equal(source.Id, p.SourceId));
        Assert.All(points, p => Assert.True(p.ReceivedTimestamp >= before));
        // In the order of the variables of the source.
        Assert.Equal(
            source.OpcUaVariableEndpoints.Select(v => (v.Id, v.Path)),
            points.Select(p => (p.VariableId, p.Path))
        );
        Assert.Equal(21.5, points[0].Value);
        Assert.Equal(true, points[1].Value);
        Assert.Equal(0, points[2].Value);
        Assert.Equal("Idle", points[3].Value);
        Assert.Equal(new[] { 1.5, 2.5, 3.5 }, points[4].Value);
    }

    [Fact]
    public async Task ReadAsync_Object_ReturnsAllItsVariablesAsOneStructure()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(
                _server,
                [TestOpcUaServer.FolderPath, TestOpcUaServer.PathOf(TestOpcUaServerOptions.State)]
            )
        );
        await connector.ConnectAsync(Ct);
        _server.NodeManager.SetValue(TestOpcUaServerOptions.Counter.Name, 42);

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.Equal(2, result.Value.Count);
        DataPoint machine = result.Value[0];
        Assert.Equal(TestOpcUaServer.FolderPath, machine.Path);
        Assert.Equal(DataQuality.Good, machine.Quality);
        Dictionary<string, object?> value = Assert.IsType<Dictionary<string, object?>>(machine.Value);
        Assert.Equal(["Temperature", "Running", "Counter", "State", "Setpoints"], value.Keys);
        Assert.Equal(42, value["Counter"]);
        // A plain variable next to it is read as before.
        Assert.Equal("Idle", result.Value[1].Value);
    }

    [Fact]
    public async Task ReadAsync_StructureWithIncompleteDefinition_IsDecoded()
    {
        // As OPC PLC serves the types of NodeSet2 files: the definition lacks base type and default encoding.
        await _server.RestartAsync(new TestOpcUaServerOptions { IncompleteStructure = true }, Ct);
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, [TestOpcUaServer.PathOf(TestNodeManager.POSITION_NAME)])
        );
        await connector.ConnectAsync(Ct);

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Dictionary<string, object?> position = Assert.IsType<Dictionary<string, object?>>(
            Assert.Single(result.Value).Value
        );
        Assert.Equal(1.5, position["X"]);
        Assert.Equal(-2.5, position["Y"]);
    }

    [Fact]
    public async Task ReadAsync_ReadsValueChangedOnServer()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await connector.ConnectAsync(Ct);

        _server.NodeManager.SetValue(TestOpcUaServerOptions.Temperature.Name, 73.4);
        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.Equal(73.4, Assert.Single(result.Value).Value);
    }

    [Fact]
    public async Task ReadAsync_UncertainStatusOnServer_IsUncertain()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await connector.ConnectAsync(Ct);

        _server.NodeManager.SetValue(
            TestOpcUaServerOptions.Temperature.Name,
            22.0,
            StatusCodes.UncertainLastUsableValue
        );
        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        DataPoint point = Assert.Single(result.Value);
        Assert.Equal(DataQuality.Uncertain, point.Quality);
        Assert.Equal(22.0, point.Value);
    }

    [Fact]
    public async Task ReadAsync_UnknownNode_IsBadAndOtherValuesAreStillRead()
    {
        OpcUaDataSource source = TestClient.CreateSource(
            _server,
            [TestOpcUaServer.PathOf("DoesNotExist"), TestOpcUaServer.PathOf(TestOpcUaServerOptions.State)]
        );
        await using IDataSourceConnector connector = _client.CreateConnector(source);
        await connector.ConnectAsync(Ct);

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.Equal(DataQuality.Bad, result.Value[0].Quality);
        Assert.Null(result.Value[0].Value);
        Assert.Equal(DataQuality.Good, result.Value[1].Quality);
        Assert.Equal("Idle", result.Value[1].Value);
    }

    [Fact]
    public async Task ReadAsync_NamespaceIndexPath_ReadsTheSameNodeAsNamespaceUri()
    {
        // The index the server assigned to the test namespace; servers number their namespaces freely.
        ushort index = _server.NodeManager.TestNamespaceIndex;
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(
                _server,
                [$"ns={index};s={TestNodeManager.FOLDER_NAME}.{TestOpcUaServerOptions.State.Name}"]
            )
        );
        await connector.ConnectAsync(Ct);

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.Equal("Idle", Assert.Single(result.Value).Value);
    }

    [Fact]
    public async Task ReadAsync_StandardServerNode_IsRead()
    {
        // Server/ServerStatus/CurrentTime
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, ["i=2258"])
        );
        await connector.ConnectAsync(Ct);

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        DataPoint point = Assert.Single(result.Value);
        Assert.Equal(DataQuality.Good, point.Quality);
        DateTime serverTime = Assert.IsType<DateTime>(point.Value);
        Assert.Equal(DateTimeKind.Utc, serverTime.Kind);
        Assert.InRange(serverTime, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task ReadAsync_AfterDisconnect_IsUnavailable()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await connector.ConnectAsync(Ct);

        await connector.DisconnectAsync(Ct);
        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        Assert.False(connector.IsConnected);
        Assert.Equal(0, _client.OpcUaClient.SessionCount);
    }
}
