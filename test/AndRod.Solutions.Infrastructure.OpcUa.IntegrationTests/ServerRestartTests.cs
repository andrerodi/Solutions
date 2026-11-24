using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Ardalis.Result;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>
/// The server is restarted while data sources are connected, as when a PLC reboots or loads a new program.
/// </summary>
/// <remarks>
/// Observes the client through its log messages, as the session switch happens in the background.
/// </remarks>
public sealed class ServerRestartTests : IAsyncLifetime
{
    // Parts of the client's log message templates.
    private const string SESSION_KEPT = "without changes to its namespaces or data types; keeping the session";
    private const string SESSION_OUTDATED = "is outdated";
    private const string RESUBSCRIBED = "Resubscribed data source";

    private static readonly string Temperature = TestOpcUaServerOptions.Temperature.Name;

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
    public async Task Restart_SameModel_KeepsSessionAndSubscription()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(_ => true, "before the restart");

        await _server.RestartAsync(cancellationToken: Ct);
        await _client.Logs.WaitForAsync(SESSION_KEPT);

        // The subscription is recreated on the new server session.
        await TestWait.UntilAsync(
            () => _server.NodeManager.DataSourceSubscriptionCount == 1,
            "the subscription was recreated on the restarted server"
        );
        _server.NodeManager.SetValue(Temperature, 55.5);
        await stream.FirstMatchAsync(p => Equals(p.Value, 55.5), "after the restart");
        Assert.False(_client.Logs.Contains(SESSION_OUTDATED));
        Assert.Equal(1, _client.OpcUaClient.SessionCount);
    }

    [Fact]
    public async Task Restart_NamespaceTableChanged_MovesSubscriptionToNewSession()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(_ => true, "before the restart");
        ushort indexBefore = _server.NodeManager.TestNamespaceIndex;

        await _server.RestartAsync(
            _server.Options with
            {
                NamespaceUrisBefore = ["urn:androd:solutions:another-model"],
            },
            Ct
        );
        // The data source path uses the namespace URI, which now resolves to another index.
        Assert.NotEqual(indexBefore, _server.NodeManager.TestNamespaceIndex);
        _server.NodeManager.SetValue(Temperature, 66.6);

        // Reading the stream moves the subscription to the new session; the new monitored item starts with the
        // current value.
        await stream.FirstMatchAsync(p => Equals(p.Value, 66.6), "on the new session");
        Assert.True(_client.Logs.Contains(SESSION_OUTDATED));
        Assert.True(_client.Logs.Contains(RESUBSCRIBED));
        // The outdated session is closed once no data source uses it. Only the server can tell: the client's
        // SessionCount does not count retired sessions.
        await TestWait.UntilAsync(
            () => _server.NodeManager.SessionCount == 1,
            "the server closed the outdated session"
        );
        Assert.Equal(1, _client.OpcUaClient.SessionCount);
    }

    [Fact]
    public async Task Restart_NamespaceTableChanged_ReadSwitchesToNewSession()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.State)
        );

        await _server.RestartAsync(
            _server.Options with
            {
                NamespaceUrisBefore = ["urn:androd:solutions:another-model"],
            },
            Ct
        );
        await _client.Logs.WaitForAsync(SESSION_OUTDATED);
        _server.NodeManager.SetValue(TestOpcUaServerOptions.State.Name, "Running");
        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        DataPoint point = Assert.Single(result.Value);
        Assert.Equal(DataQuality.Good, point.Quality);
        Assert.Equal("Running", point.Value);
    }

    [Fact]
    public async Task Restart_VariableRemoved_YieldsBadDataPointAndOtherVariablesContinue()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature, TestOpcUaServerOptions.Counter)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(p => p.Path == TestOpcUaServer.PathOf(Temperature), "before the restart");

        await _server.RestartAsync(
            _server.Options with
            {
                Variables = [.. _server.Options.Variables.Where(v => v.Name != Temperature)],
            },
            Ct
        );

        DataPoint removed = await stream.FirstMatchAsync(
            p => p.Path == TestOpcUaServer.PathOf(Temperature) && p.Quality == DataQuality.Bad,
            "reporting the removed temperature as Bad"
        );
        Assert.Null(removed.Value);
        await TestWait.UntilAsync(
            () => _server.NodeManager.DataSourceSubscriptionCount == 1,
            "the subscription was recreated on the restarted server"
        );
        _server.NodeManager.SetValue(TestOpcUaServerOptions.Counter.Name, 7);
        await stream.FirstMatchAsync(p => Equals(p.Value, 7), "for the counter after the restart");
    }

    [Fact]
    public async Task Restart_ServerDownForAWhile_SubscriptionResumes()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(_ => true, "before the outage");

        await _server.StopAsync();
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        await _server.RestartAsync(cancellationToken: Ct);

        await TestWait.UntilAsync(
            () => _server.NodeManager.DataSourceSubscriptionCount == 1,
            "the subscription was recreated after the outage"
        );
        _server.NodeManager.SetValue(Temperature, 12.3);
        await stream.FirstMatchAsync(p => Equals(p.Value, 12.3), "after the outage");
        Assert.True(connector.IsConnected);
    }

    private async Task<IDataSourceConnector> ConnectAsync(OpcUaDataSource source)
    {
        IDataSourceConnector connector = _client.CreateConnector(source);
        Result result = await connector.ConnectAsync(Ct);
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));

        return connector;
    }
}
