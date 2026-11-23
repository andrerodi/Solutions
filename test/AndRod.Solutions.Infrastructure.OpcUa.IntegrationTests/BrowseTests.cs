using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Ardalis.Result;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>Browsing the address space of a real OPC UA server, to select the variables of a data source.</summary>
public sealed class BrowseTests : IAsyncLifetime
{
    private readonly TestClient _client = new();
    private TestOpcUaServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server = await TestOpcUaServer.StartAsync(
            new TestOpcUaServerOptions { StructureWithMembers = true },
            Ct
        );
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task BrowseAsync_NotConnected_IsUnavailable()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(TestClient.CreateSource(_server));

        Result<DataSourceBrowseResult> result = await connector.BrowseAsync(Ct);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task BrowseAsync_ReturnsTheWholeServerBelowObjects()
    {
        DataSourceBrowseResult browsed = await BrowseAsync();

        Assert.False(browsed.IsTruncated);
        // The standard Server object is part of the server too.
        Assert.Contains(browsed.Nodes, node => node.Path == "i=2253" && node.Kind == DataSourceNodeKind.Object);

        DataSourceNode machine = Assert.Single(browsed.Nodes, node => node.Path == TestOpcUaServer.FolderPath);
        Assert.Equal(TestNodeManager.FOLDER_NAME, machine.Name);
        Assert.Equal(DataSourceNodeKind.Object, machine.Kind);
        Assert.True(machine.IsSelectable);
        Assert.Equal(
            ["Temperature", "Running", "Counter", "State", "Setpoints", TestNodeManager.MOTOR_NAME],
            machine.Children.Select(child => child.Name)
        );

        DataSourceNode temperature = machine.Children[0];
        Assert.Equal(TestOpcUaServer.PathOf(TestOpcUaServerOptions.Temperature), temperature.Path);
        Assert.Equal(DataSourceNodeKind.Variable, temperature.Kind);
        Assert.Equal("Double", temperature.DataType);
        Assert.True(temperature.IsSelectable);
        Assert.Equal("Double[]", machine.Children[4].DataType);
    }

    [Fact]
    public async Task BrowseAsync_ReturnsTheMembersOfAStructure()
    {
        DataSourceBrowseResult browsed = await BrowseAsync();

        DataSourceNode motor = Assert.Single(
            browsed.Nodes.Single(node => node.Path == TestOpcUaServer.FolderPath).Children,
            node => node.Name == TestNodeManager.MOTOR_NAME
        );
        Assert.Equal(DataSourceNodeKind.Variable, motor.Kind);
        Assert.Equal("Structure", motor.DataType);
        Assert.True(motor.IsSelectable);

        Assert.Equal(["Speed", "Running", "Diagnostics"], motor.Children.Select(child => child.Name));
        Assert.Equal(TestOpcUaServer.PathOf("Motor.Speed"), motor.Children[0].Path);
        Assert.Equal("Double", motor.Children[0].DataType);
        Assert.True(motor.Children[0].IsSelectable);
        // The user may not read it.
        Assert.False(motor.Children[2].IsSelectable);
    }

    [Fact]
    public async Task BrowseAsync_SelectedPathsCanBeRead()
    {
        DataSourceBrowseResult browsed = await BrowseAsync();
        DataSourceNode motor = browsed
            .Nodes.Single(node => node.Path == TestOpcUaServer.FolderPath)
            .Children.Single(node => node.Name == TestNodeManager.MOTOR_NAME);

        await using IDataSourceConnector connector = _client.CreateConnector(
            TestClient.CreateSource(_server, [motor.Children[0].Path, motor.Children[1].Path])
        );
        await connector.ConnectAsync(Ct);

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.All(result.Value, point => Assert.Equal(DataQuality.Good, point.Quality));
        Assert.Equal([1200.0, true], result.Value.Select(point => point.Value));
    }

    private async Task<DataSourceBrowseResult> BrowseAsync()
    {
        await using IDataSourceConnector connector = _client.CreateConnector(TestClient.CreateSource(_server));
        Result connected = await connector.ConnectAsync(Ct);
        Assert.True(connected.IsSuccess, string.Join("; ", connected.Errors));

        Result<DataSourceBrowseResult> result = await connector.BrowseAsync(Ct);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));

        return result.Value;
    }
}
