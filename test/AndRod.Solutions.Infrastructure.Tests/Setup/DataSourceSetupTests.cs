using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataSources.DeleteDataSource;
using AndRod.Solutions.Application.DataSources.GetDataSources;
using AndRod.Solutions.Application.DataSources.OpcUa.AddOpcUaDataSourceVariables;
using AndRod.Solutions.Application.DataSources.OpcUa.CreateOpcUaDataSource;
using AndRod.Solutions.Application.DataSources.OpcUa.GetOpcUaDataSource;
using AndRod.Solutions.Application.DataSources.OpcUa.UpdateOpcUaDataSource;
using AndRod.Solutions.Application.DataSources.RemoveDataSourceVariable;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.Routes;
using AndRod.Solutions.Infrastructure.Persistence;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Tests.Setup;

public sealed class DataSourceSetupTests : IAsyncDisposable
{
    private readonly MediatorTestHost _host = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private Task<Result<DataSourceId>> CreateAsync(
        string name = "Line 1",
        string url = "opc.tcp://plc:4840",
        string? userName = "operator",
        string? password = "s3cret"
    ) => _host.SendAsync(new CreateOpcUaDataSourceCommand(name, url, "Basic256Sha256", userName, password));

    private async Task<OpcUaDataSource> LoadAsync(DataSourceId id)
    {
        await using AppDbContext db = _host.Db.CreateContext();
        return await db.DataSources.OfType<OpcUaDataSource>().SingleAsync(s => s.Id == id, Ct);
    }

    private async Task<OpcUaDataSourceDetails> DetailsAsync(DataSourceId id) =>
        (await _host.QueryAsync(new GetOpcUaDataSourceQuery(id))).Value;

    [Fact]
    public async Task Create_StoresSourceWithLogin()
    {
        Result<DataSourceId> created = await CreateAsync();

        Assert.True(created.IsSuccess, string.Join("; ", created.Errors));
        OpcUaDataSource stored = await LoadAsync(created.Value);
        Assert.Equal("Line 1", stored.Name);
        Assert.Equal(new Uri("opc.tcp://plc:4840"), stored.Configuration.EndpointUrl);
        Assert.Equal("operator", stored.Configuration.UserName);
        Assert.Equal("s3cret", stored.Configuration.Password.Value);
    }

    [Fact]
    public async Task Create_WithoutUserName_IsAnonymous()
    {
        Result<DataSourceId> created = await CreateAsync(userName: "", password: "ignored");

        OpcUaDataSourceDetails details = await DetailsAsync(created.Value);
        Assert.Equal("", details.UserName);
        Assert.False(details.HasPassword);
    }

    [Fact]
    public async Task Create_UserWithoutPassword_IsInvalid()
    {
        Result<DataSourceId> created = await CreateAsync(password: "");

        Assert.Equal(ResultStatus.Invalid, created.Status);
    }

    [Theory]
    [InlineData("http://plc:4840")]
    [InlineData("not a url")]
    public async Task Create_NonOpcTcpUrl_IsInvalid(string url)
    {
        Result<DataSourceId> created = await CreateAsync(url: url);

        Assert.Equal(ResultStatus.Invalid, created.Status);
    }

    [Fact]
    public async Task Create_NameRejectedByDomain_IsInvalid()
    {
        Result<DataSourceId> created = await CreateAsync(name: "Line #1");

        Assert.Equal(ResultStatus.Invalid, created.Status);
    }

    [Fact]
    public async Task Create_ExistingName_IsConflict()
    {
        await CreateAsync();

        Result<DataSourceId> created = await CreateAsync();

        Assert.Equal(ResultStatus.Conflict, created.Status);
    }

    [Fact]
    public async Task Update_WithoutNewPassword_KeepsStoredPassword()
    {
        DataSourceId id = (await CreateAsync()).Value;
        OpcUaDataSourceDetails details = await DetailsAsync(id);

        Result updated = await _host.SendAsync(
            new UpdateOpcUaDataSourceCommand(
                id,
                details.Version,
                "Line 2",
                "opc.tcp://plc2:4840",
                "None",
                "operator",
                ""
            )
        );

        Assert.True(updated.IsSuccess, string.Join("; ", updated.Errors));
        OpcUaDataSource stored = await LoadAsync(id);
        Assert.Equal("Line 2", stored.Name);
        Assert.Equal(new Uri("opc.tcp://plc2:4840"), stored.Configuration.EndpointUrl);
        Assert.Equal("None", stored.Configuration.SecurityPolicy);
        Assert.Equal("s3cret", stored.Configuration.Password.Value);
    }

    [Fact]
    public async Task Update_WithNewPassword_ReplacesIt()
    {
        DataSourceId id = (await CreateAsync()).Value;
        OpcUaDataSourceDetails details = await DetailsAsync(id);

        await _host.SendAsync(
            new UpdateOpcUaDataSourceCommand(
                id,
                details.Version,
                "Line 1",
                "opc.tcp://plc:4840",
                "None",
                "admin",
                "n3w"
            )
        );

        OpcUaDataSource stored = await LoadAsync(id);
        Assert.Equal("admin", stored.Configuration.UserName);
        Assert.Equal("n3w", stored.Configuration.Password.Value);
    }

    [Fact]
    public async Task Update_FromAnonymousToUserWithoutPassword_IsInvalid()
    {
        DataSourceId id = (await CreateAsync(userName: null, password: null)).Value;
        OpcUaDataSourceDetails details = await DetailsAsync(id);

        Result updated = await _host.SendAsync(
            new UpdateOpcUaDataSourceCommand(
                id,
                details.Version,
                "Line 1",
                "opc.tcp://plc:4840",
                "None",
                "operator",
                null
            )
        );

        Assert.Equal(ResultStatus.Invalid, updated.Status);
    }

    [Fact]
    public async Task Update_StaleVersion_IsConflictAndChangesNothing()
    {
        DataSourceId id = (await CreateAsync()).Value;
        long staleVersion = (await DetailsAsync(id)).Version;
        await _host.SendAsync(
            new UpdateOpcUaDataSourceCommand(id, staleVersion, "Line 2", "opc.tcp://plc:4840", "None", "operator", null)
        );

        Result updated = await _host.SendAsync(
            new UpdateOpcUaDataSourceCommand(id, staleVersion, "Line 3", "opc.tcp://plc:4840", "None", "operator", null)
        );

        Assert.Equal(ResultStatus.Conflict, updated.Status);
        Assert.Equal("Line 2", (await LoadAsync(id)).Name);
    }

    [Fact]
    public async Task Update_ToNameOfOtherSource_IsConflict()
    {
        await CreateAsync(name: "Line 1");
        DataSourceId id = (await CreateAsync(name: "Line 2")).Value;
        OpcUaDataSourceDetails details = await DetailsAsync(id);

        Result updated = await _host.SendAsync(
            new UpdateOpcUaDataSourceCommand(
                id,
                details.Version,
                "Line 1",
                "opc.tcp://plc:4840",
                "None",
                "operator",
                null
            )
        );

        Assert.Equal(ResultStatus.Conflict, updated.Status);
    }

    [Fact]
    public async Task Update_KeepingOwnName_Succeeds()
    {
        DataSourceId id = (await CreateAsync()).Value;
        OpcUaDataSourceDetails details = await DetailsAsync(id);

        Result updated = await _host.SendAsync(
            new UpdateOpcUaDataSourceCommand(
                id,
                details.Version,
                "Line 1",
                "opc.tcp://plc:4841",
                "None",
                "operator",
                null
            )
        );

        Assert.True(updated.IsSuccess, string.Join("; ", updated.Errors));
    }

    [Fact]
    public async Task AddVariables_SkipsPathsAlreadyPresent()
    {
        DataSourceId id = (await CreateAsync()).Value;
        await _host.SendAsync(new AddOpcUaDataSourceVariablesCommand(id, [new("ns=2;s=A")]));

        Result<int> added = await _host.SendAsync(
            new AddOpcUaDataSourceVariablesCommand(id, [new("ns=2;s=A"), new("ns=2;s=B"), new("ns=2;s=B")])
        );

        Assert.Equal(1, added.Value);
        Assert.Equal(["ns=2;s=A", "ns=2;s=B"], (await DetailsAsync(id)).Variables.Select(v => v.Path));
    }

    [Fact]
    public async Task AddVariables_StoresNameOrDerivesItFromThePath()
    {
        DataSourceId id = (await CreateAsync()).Value;

        await _host.SendAsync(
            new AddOpcUaDataSourceVariablesCommand(
                id,
                [new("ns=2;s=Line1.Temp", "Temperature"), new("ns=2;s=Line1.Speed")]
            )
        );

        IReadOnlyList<DataSourceVariableDetails> variables = (await DetailsAsync(id)).Variables;
        Assert.Equal("Temperature", variables.Single(v => v.Path == "ns=2;s=Line1.Temp").Name);
        Assert.Equal("Line1.Speed", variables.Single(v => v.Path == "ns=2;s=Line1.Speed").Name);
    }

    [Fact]
    public async Task AddVariables_InvalidNodeId_IsInvalid()
    {
        DataSourceId id = (await CreateAsync()).Value;

        Result<int> added = await _host.SendAsync(
            new AddOpcUaDataSourceVariablesCommand(id, [new("Machine1.Temperature")])
        );

        Assert.Equal(ResultStatus.Invalid, added.Status);
        Assert.Empty((await DetailsAsync(id)).Variables);
    }

    [Fact]
    public async Task RemoveVariable_RemovesOnlyThatVariable()
    {
        DataSourceId id = (await CreateAsync()).Value;
        await _host.SendAsync(new AddOpcUaDataSourceVariablesCommand(id, [new("ns=2;s=A"), new("ns=2;s=B")]));
        DataSourceVariableId a = (await DetailsAsync(id)).Variables.Single(v => v.Path == "ns=2;s=A").Id;

        Result removed = await _host.SendAsync(new RemoveDataSourceVariableCommand(id, a));

        Assert.True(removed.IsSuccess);
        Assert.Equal(["ns=2;s=B"], (await DetailsAsync(id)).Variables.Select(v => v.Path));
    }

    [Fact]
    public async Task Delete_RemovesSourceWithVariables()
    {
        DataSourceId id = (await CreateAsync()).Value;
        await _host.SendAsync(new AddOpcUaDataSourceVariablesCommand(id, [new("ns=2;s=A")]));

        Result deleted = await _host.SendAsync(new DeleteDataSourceCommand(id));

        Assert.True(deleted.IsSuccess);
        await using AppDbContext db = _host.Db.CreateContext();
        Assert.False(await db.DataSources.AnyAsync(Ct));
        Assert.False(await db.Set<DataSourceVariable>().AnyAsync(Ct));
    }

    [Fact]
    public async Task Delete_UsedByRoute_IsConflictNamingTheRoute()
    {
        DataSourceId id = (await CreateAsync()).Value;
        MqttDataTarget target = MqttDataTarget.Create(
            "Broker",
            MqttDataTargetConfiguration.Create(new Uri("mqtt://broker"), [MqttTopicLevel.Path])
        );
        _host.Seed(target, Route.Create("Line 1 to broker", [id], [target.Id]));

        Result deleted = await _host.SendAsync(new DeleteDataSourceCommand(id));

        Assert.Equal(ResultStatus.Conflict, deleted.Status);
        Assert.Contains("'Line 1 to broker'", Assert.Single(deleted.Errors));
    }

    [Fact]
    public async Task Delete_Unknown_IsNotFound()
    {
        Result deleted = await _host.SendAsync(new DeleteDataSourceCommand(DataSourceId.New()));

        Assert.Equal(ResultStatus.NotFound, deleted.Status);
    }

    [Fact]
    public async Task List_ShowsVariableCountAndRoutes()
    {
        DataSourceId id = (await CreateAsync()).Value;
        await _host.SendAsync(new AddOpcUaDataSourceVariablesCommand(id, [new("ns=2;s=A"), new("ns=2;s=B")]));
        MqttDataTarget target = MqttDataTarget.Create(
            "Broker",
            MqttDataTargetConfiguration.Create(new Uri("mqtt://broker"), [MqttTopicLevel.Path])
        );
        _host.Seed(target, Route.Create("Line 1 to broker", [id], [target.Id]));

        DataSourceSummary summary = Assert.Single(await _host.QueryAsync(new GetDataSourcesQuery()));

        Assert.Equal("OPC UA", summary.Kind);
        Assert.Equal(2, summary.VariableCount);
        Assert.Equal(["Line 1 to broker"], summary.RouteNames);
    }

    [Fact]
    public async Task Delete_UsedAsSecondSourceOfRoute_IsConflictNamingTheRoute()
    {
        DataSourceId id = (await CreateAsync()).Value;
        OpcUaDataSource first = OpcUaDataSource.Create(
            "First",
            OpcUaDataSourceConfiguration.Create(new Uri("opc.tcp://plc:4840"), "None", "anonymous", Secret.Empty)
        );
        MqttDataTarget target = MqttDataTarget.Create(
            "Broker",
            MqttDataTargetConfiguration.Create(new Uri("mqtt://broker"), [MqttTopicLevel.Path])
        );
        _host.Seed(first, target, Route.Create("Two sources", [first.Id, id], [target.Id]));

        Result deleted = await _host.SendAsync(new DeleteDataSourceCommand(id));

        Assert.Equal(ResultStatus.Conflict, deleted.Status);
        Assert.Contains("'Two sources'", Assert.Single(deleted.Errors));
    }

    [Fact]
    public async Task List_ShowsRoutesOfEverySource()
    {
        DataSourceId id = (await CreateAsync(name: "Second")).Value;
        OpcUaDataSource first = OpcUaDataSource.Create(
            "First",
            OpcUaDataSourceConfiguration.Create(new Uri("opc.tcp://plc:4840"), "None", "anonymous", Secret.Empty)
        );
        MqttDataTarget target = MqttDataTarget.Create(
            "Broker",
            MqttDataTargetConfiguration.Create(new Uri("mqtt://broker"), [MqttTopicLevel.Path])
        );
        _host.Seed(first, target, Route.Create("Two sources", [first.Id, id], [target.Id]));

        IReadOnlyList<DataSourceSummary> summaries = await _host.QueryAsync(new GetDataSourcesQuery());

        Assert.Equal(2, summaries.Count);
        Assert.All(summaries, s => Assert.Equal(["Two sources"], s.RouteNames));
    }
}
