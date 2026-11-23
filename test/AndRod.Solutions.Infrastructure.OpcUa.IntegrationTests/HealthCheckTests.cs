using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Ardalis.Result;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>Checking the health of a real OPC UA server.</summary>
public sealed class HealthCheckTests : IAsyncLifetime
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
    public async Task CheckHealthAsync_RunningServer_IsHealthy()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        Result connected = await connector.ConnectAsync(Ct);
        Assert.True(connected.IsSuccess, string.Join("; ", connected.Errors));

        HealthCheckResult result = await connector.CheckHealthAsync(Ct);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Contains("is running", result.Description);
    }

    [Fact]
    public async Task CheckHealthAsync_NotConnected_IsUnhealthy()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );

        HealthCheckResult result = await connector.CheckHealthAsync(Ct);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task CheckHealthAsync_ServerStoppedAfterConnecting_IsUnhealthy()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, TestOpcUaServerOptions.Temperature)
        );
        Result connected = await connector.ConnectAsync(Ct);
        Assert.True(connected.IsSuccess, string.Join("; ", connected.Errors));
        await _server.StopAsync();

        // Bounded like the health monitor bounds it; a check that never returns fails the test.
        using CancellationTokenSource timeout = TestWait.CreateTimeout();
        HealthCheckResult result = await connector.CheckHealthAsync(timeout.Token);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }
}
