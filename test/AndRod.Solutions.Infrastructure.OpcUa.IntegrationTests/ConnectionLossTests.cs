using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Ardalis.Result;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>
/// The connection to the server is lost while a data source is subscribed, as when a PLC is switched off, or its
/// password is changed while the client is connected.
/// </summary>
public sealed class ConnectionLossTests : IAsyncLifetime
{
    // Parts of the log message templates.
    private const string LOGINS_STOPPED = "not logging in again with the same credentials";
    private const string ACTIVATE_FAILED = "SESSION ACTIVATE failed";

    private static readonly Dictionary<string, string> Users = new() { ["operator"] = "operator-password" };

    private static readonly string Temperature = TestOpcUaServerOptions.Temperature.Name;

    private TestClient _client = new();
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
    public async Task ConnectionLost_YieldsBadDataPointThenCurrentValueAfterReconnect()
    {
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(p => p.Quality == DataQuality.Good, "before the outage");

        await _server.StopAsync();

        DataPoint lost = await stream.FirstMatchAsync(p => p.Quality == DataQuality.Bad, "while disconnected");
        Assert.Equal(TestOpcUaServer.PathOf(Temperature), lost.Path);
        Assert.Null(lost.Value);

        await _server.RestartAsync(cancellationToken: Ct);

        // Not changed on the server: the current value must still replace the bad one.
        DataPoint restored = await stream.FirstMatchAsync(
            p => p.Quality == DataQuality.Good,
            "with the current value after reconnecting"
        );
        Assert.Equal(TestOpcUaServerOptions.Temperature.InitialValue.AsBoxedObject(), restored.Value);
        await TestWait.UntilAsync(
            () => _server.NodeManager.DataSourceSubscriptionCount == 1,
            "one subscription runs on the server"
        );
    }

    [Fact]
    public async Task LoginRejectedOnReconnect_StopsLoggingInUntilTheDelayPassed()
    {
        await _server.RestartAsync(new TestOpcUaServerOptions { Users = Users }, Ct);
        TimeSpan loginRetryDelay = TimeSpan.FromSeconds(10);
        await ReplaceClientAsync(new TestClient(loginRetryDelay: loginRetryDelay));
        await using IDataSourceConnector connector = await ConnectAsync(
            TestClient.CreateSource(_server, [TestOpcUaServer.PathOf(Temperature)], "operator", "operator-password")
        );
        await using IAsyncEnumerator<DataPoint> stream = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await stream.FirstMatchAsync(p => p.Quality == DataQuality.Good, "before the password changed");

        // As when the password is changed on the server while the client is connected.
        await _server.RestartAsync(
            _server.Options with
            {
                Users = new Dictionary<string, string> { ["operator"] = "changed-password" },
            },
            Ct
        );
        await stream.FirstMatchAsync(p => p.Quality == DataQuality.Bad, "while the login is rejected");
        await _client.Logs.WaitForAsync(LOGINS_STOPPED);
        int loginsBefore = _server.Logs.Count(ACTIVATE_FAILED);

        // The managed session keeps reconnecting and the connector keeps trying to open a new session, but neither
        // may log in before the delay passed.
        await Task.Delay(loginRetryDelay * 0.7, Ct);
        Assert.Equal(loginsBefore, _server.Logs.Count(ACTIVATE_FAILED));
        Assert.True(
            loginsBefore <= 6,
            $"Logged in {loginsBefore} times before stopping; the login gate allows two reconnect attempts."
        );

        // Logs in again once the delay passed, and is rejected again.
        await _client.Logs.WaitForAsync(LOGINS_STOPPED, count: 2);
    }

    private async Task ReplaceClientAsync(TestClient client)
    {
        await _client.DisposeAsync();
        _client = client;
    }

    private async Task<IDataSourceConnector> ConnectAsync(OpcUaDataSource source)
    {
        IDataSourceConnector connector = _client.CreateConnector(source);
        Result result = await connector.ConnectAsync(Ct);
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));

        return connector;
    }
}
