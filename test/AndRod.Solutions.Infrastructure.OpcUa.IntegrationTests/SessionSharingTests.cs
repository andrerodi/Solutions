using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Ardalis.Result;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>Data sources of the same server sharing one OPC UA session.</summary>
public sealed class SessionSharingTests : IAsyncLifetime
{
    private static readonly Dictionary<string, string> Users = new()
    {
        ["operator"] = "operator-password",
        ["engineer"] = "engineer-password",
    };

    private readonly TestClient _client = new();
    private TestOpcUaServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server = await TestOpcUaServer.StartAsync(new TestOpcUaServerOptions { Users = Users }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task ConnectAsync_ValidUser_ReadsValues()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "operator-password")
        );

        Result connected = await connector.ConnectAsync(Ct);
        Result<IReadOnlyList<DataPoint>> read = await connector.ReadAsync(Ct);

        Assert.True(connected.IsSuccess, string.Join("; ", connected.Errors));
        Assert.Equal(21.5, Assert.Single(read.Value).Value);
    }

    [Fact]
    public async Task ConnectAsync_WrongPassword_IsUnavailable()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "wrong-password")
        );
        using CancellationTokenSource timeout = TestWait.CreateTimeout();
        Result result;

        try
        {
            result = await connector.ConnectAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (TestWait.TimedOut(timeout))
        {
            Assert.Fail(
                $"ConnectAsync did not return within {TestWait.Timeout.TotalSeconds:0}s for a rejected login; "
                    + "IDataSourceConnector.ConnectAsync should report it as Unavailable."
            );
            return;
        }

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        Assert.Equal(0, _client.OpcUaClient.SessionCount);
    }

    [Fact]
    public async Task ConnectAsync_SameUser_SharesOneSession()
    {
        await using IDataSourceConnector first = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "operator-password")
        );
        await using IDataSourceConnector second = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "operator-password")
        );

        await first.ConnectAsync(Ct);
        await second.ConnectAsync(Ct);

        Assert.Equal(1, _client.OpcUaClient.SessionCount);
        Assert.Equal(1, _server.NodeManager.SessionCount);
    }

    [Fact]
    public async Task ConnectAsync_DifferentUsers_OpenSeparateSessions()
    {
        await using IDataSourceConnector operatorConnector = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "operator-password")
        );
        await using IDataSourceConnector engineerConnector = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "engineer", "engineer-password")
        );

        await operatorConnector.ConnectAsync(Ct);
        await engineerConnector.ConnectAsync(Ct);

        Assert.Equal(2, _client.OpcUaClient.SessionCount);
        Assert.Equal(2, _server.NodeManager.SessionCount);
    }

    [Fact]
    public async Task DisconnectAsync_OneOfTwo_KeepsSessionAndOtherSubscriptionRunning()
    {
        IDataSourceConnector leaving = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "operator-password")
        );
        await using IDataSourceConnector staying = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "operator-password")
        );
        await leaving.ConnectAsync(Ct);
        await staying.ConnectAsync(Ct);
        await using IAsyncEnumerator<DataPoint> leavingStream = leaving.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await using IAsyncEnumerator<DataPoint> stayingStream = staying.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        await leavingStream.FirstMatchAsync(_ => true, "for the leaving connector");
        await stayingStream.FirstMatchAsync(_ => true, "for the staying connector");
        Assert.Equal(2, _server.NodeManager.DataSourceSubscriptionCount);

        await leaving.DisposeAsync();

        // Only the subscription of the leaving connector is deleted; the shared session stays open.
        await TestWait.UntilAsync(
            () => _server.NodeManager.DataSourceSubscriptionCount == 1,
            "the server deleted the subscription of the leaving connector"
        );
        Assert.Equal(1, _client.OpcUaClient.SessionCount);
        _server.NodeManager.SetValue(TestOpcUaServerOptions.Temperature.Name, 42.0);
        await stayingStream.FirstMatchAsync(p => Equals(p.Value, 42.0), "with the changed temperature");
    }

    [Fact]
    public async Task DisconnectAsync_Last_ClosesSessionOnServer()
    {
        await using IDataSourceConnector first = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "operator-password")
        );
        await using IDataSourceConnector second = _client.CreateConnector(
            TestClient.CreateSource(_server, Paths, "operator", "operator-password")
        );
        await first.ConnectAsync(Ct);
        await second.ConnectAsync(Ct);

        await first.DisconnectAsync(Ct);
        Assert.Equal(1, _server.NodeManager.SessionCount);
        await second.DisconnectAsync(Ct);

        Assert.Equal(0, _client.OpcUaClient.SessionCount);
        await TestWait.UntilAsync(
            () => _server.NodeManager.SessionCount == 0,
            "the server closed the session"
        );
    }

    private static string[] Paths => [TestOpcUaServer.PathOf(TestOpcUaServerOptions.Temperature)];
}
