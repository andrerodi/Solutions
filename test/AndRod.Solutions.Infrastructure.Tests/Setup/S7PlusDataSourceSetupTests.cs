using AndRod.Solutions.Application.DataSources.AddDataSourceVariables;
using AndRod.Solutions.Application.DataSources.AddS7PlusDataSourceVariables;
using AndRod.Solutions.Application.DataSources.CreateS7PlusDataSource;
using AndRod.Solutions.Application.DataSources.GetDataSources;
using AndRod.Solutions.Application.DataSources.GetOpcUaDataSource;
using AndRod.Solutions.Application.DataSources.GetS7PlusDataSource;
using AndRod.Solutions.Application.DataSources.GetS7PlusDataSourceConnection;
using AndRod.Solutions.Application.DataSources.RemoveDataSourceVariable;
using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Application.DataSources.UpdateS7PlusDataSource;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.Persistence;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace AndRod.Solutions.Infrastructure.Tests.Setup;

public sealed class S7PlusDataSourceSetupTests : IAsyncDisposable
{
    private const string UNREACHABLE = "The PLC could not be reached, so the poll intervals were not checked.";

    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Max = TimeSpan.FromSeconds(2);

    private readonly MediatorTestHost _host = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private Task<Result<DataSourceId>> CreateAsync(
        string name = "Press 1",
        string host = "192.168.2.150",
        string? userName = "operator",
        string? password = "s3cret"
    ) =>
        _host.SendAsync(
            new CreateS7PlusDataSourceCommand(name, host, S7PlusSecurityMode.Tls, userName, password, Poll, Max)
        );

    private Task<Result<PollBudgetCheck>> UpdateAsync(
        DataSourceId id,
        long version,
        string name = "Press 1",
        string? newPassword = null,
        TimeSpan? poll = null,
        bool clearPassword = false
    ) =>
        _host.SendAsync(
            new UpdateS7PlusDataSourceCommand(
                id,
                version,
                name,
                "192.168.2.150",
                S7PlusSecurityMode.Tls,
                "operator",
                newPassword,
                poll ?? Poll,
                Max,
                clearPassword
            )
        );

    private async Task<S7PlusDataSource> LoadAsync(DataSourceId id)
    {
        await using AppDbContext db = _host.Db.CreateContext();
        return await db.DataSources.OfType<S7PlusDataSource>().SingleAsync(s => s.Id == id, Ct);
    }

    private async Task<S7PlusDataSourceDetails> DetailsAsync(DataSourceId id) =>
        (await _host.QueryAsync(new GetS7PlusDataSourceQuery(id))).Value;

    private void BudgetAnswers(Result<PollBudgetCheck> answer) =>
        _host.BudgetCheck.CheckAsync(default!, default).ReturnsForAnyArgs(answer);

    [Fact]
    public async Task Create_ThenGet_ReturnsDetailsWithoutPassword()
    {
        Result<DataSourceId> created = await CreateAsync();

        Assert.True(created.IsSuccess, string.Join("; ", created.Errors));
        S7PlusDataSourceDetails details = await DetailsAsync(created.Value);
        Assert.Equal(created.Value, details.Id);
        Assert.Equal("Press 1", details.Name);
        Assert.Equal("192.168.2.150", details.Host);
        Assert.Equal(S7PlusSecurityMode.Tls, details.SecurityMode);
        Assert.Equal("operator", details.UserName);
        Assert.True(details.HasPassword);
        Assert.Equal(Poll, details.PollInterval);
        Assert.Equal(Max, details.MaxPollInterval);
        Assert.Empty(details.Variables);
        Assert.Equal("s3cret", (await LoadAsync(created.Value)).Configuration.Password.Value);
    }

    [Fact]
    public async Task Create_WithoutLogin_HasNoUserOrPassword()
    {
        Result<DataSourceId> created = await CreateAsync(userName: " ", password: "");

        S7PlusDataSourceDetails details = await DetailsAsync(created.Value);
        Assert.Equal("", details.UserName);
        Assert.False(details.HasPassword);
    }

    [Fact]
    public async Task Create_PollIntervalOutOfRange_IsInvalid()
    {
        Result<DataSourceId> created = await _host.SendAsync(
            new CreateS7PlusDataSourceCommand(
                "Press 1",
                "plc",
                S7PlusSecurityMode.Auto,
                null,
                null,
                TimeSpan.FromMilliseconds(10),
                Max
            )
        );

        Assert.Equal(ResultStatus.Invalid, created.Status);
    }

    [Fact]
    public async Task Create_DuplicateName_Conflict()
    {
        await CreateAsync();

        Result<DataSourceId> created = await CreateAsync();

        Assert.Equal(ResultStatus.Conflict, created.Status);
    }

    [Fact]
    public async Task Update_StaleVersion_Conflict()
    {
        DataSourceId id = (await CreateAsync()).Value;
        long staleVersion = (await DetailsAsync(id)).Version;
        await UpdateAsync(id, staleVersion, name: "Press 2");

        Result<PollBudgetCheck> updated = await UpdateAsync(id, staleVersion, name: "Press 3");

        Assert.Equal(ResultStatus.Conflict, updated.Status);
        Assert.Equal("Press 2", (await LoadAsync(id)).Name);
    }

    [Fact]
    public async Task Update_EmptyNewPassword_KeepsPassword()
    {
        DataSourceId id = (await CreateAsync()).Value;

        Result<PollBudgetCheck> updated = await UpdateAsync(id, (await DetailsAsync(id)).Version, newPassword: "");

        Assert.True(updated.IsSuccess, string.Join("; ", updated.Errors));
        Assert.Equal("s3cret", (await LoadAsync(id)).Configuration.Password.Value);
    }

    [Fact]
    public async Task Update_ClearPassword_RemovesStoredPassword()
    {
        DataSourceId id = (await CreateAsync()).Value;

        Result<PollBudgetCheck> updated = await UpdateAsync(id, (await DetailsAsync(id)).Version, clearPassword: true);

        Assert.True(updated.IsSuccess, string.Join("; ", updated.Errors));
        Assert.False((await DetailsAsync(id)).HasPassword);
        Assert.Equal("", (await LoadAsync(id)).Configuration.Password.Value);
        // Another login: the poll budget is checked against it.
        await _host.BudgetCheck.ReceivedWithAnyArgs(1).CheckAsync(default!, default);
    }

    [Fact]
    public async Task Update_ClearPasswordWithNewPassword_IsInvalid()
    {
        DataSourceId id = (await CreateAsync()).Value;

        Result<PollBudgetCheck> updated = await UpdateAsync(
            id,
            (await DetailsAsync(id)).Version,
            newPassword: "other",
            clearPassword: true
        );

        Assert.Equal(ResultStatus.Invalid, updated.Status);
        Assert.Equal("s3cret", (await LoadAsync(id)).Configuration.Password.Value);
    }

    [Fact]
    public async Task Update_OnlyName_DoesNotCheckBudget()
    {
        DataSourceId id = (await CreateAsync()).Value;

        Result<PollBudgetCheck> updated = await UpdateAsync(id, (await DetailsAsync(id)).Version, name: "Press 2");

        Assert.True(updated.IsSuccess, string.Join("; ", updated.Errors));
        await _host.BudgetCheck.DidNotReceiveWithAnyArgs().CheckAsync(default!, Ct);
    }

    [Fact]
    public async Task Update_BudgetInvalid_NothingSaved()
    {
        DataSourceId id = (await CreateAsync()).Value;
        BudgetAnswers(Result.Invalid(new ValidationError("Would break 'Press 2'.")));

        Result<PollBudgetCheck> updated = await UpdateAsync(
            id,
            (await DetailsAsync(id)).Version,
            poll: TimeSpan.FromMilliseconds(1500)
        );

        Assert.Equal(ResultStatus.Invalid, updated.Status);
        Assert.Equal(Poll, (await LoadAsync(id)).Configuration.PollInterval);
        await _host
            .BudgetCheck.Received(1)
            .CheckAsync(
                Arg.Is<S7PlusDataSource>(s => s.Configuration.PollInterval == TimeSpan.FromMilliseconds(1500)),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task AddVariables_BudgetInvalid_NothingSaved()
    {
        DataSourceId id = (await CreateAsync()).Value;
        BudgetAnswers(Result.Invalid(new ValidationError("Reading 4,000 tags takes about 560 ms.")));

        Result<AddS7PlusVariablesOutcome> added = await _host.SendAsync(
            new AddS7PlusDataSourceVariablesCommand(id, [new("DB.A"), new("DB.B")])
        );

        Assert.Equal(ResultStatus.Invalid, added.Status);
        Assert.Equal("Reading 4,000 tags takes about 560 ms.", Assert.Single(added.ValidationErrors).ErrorMessage);
        Assert.Empty((await DetailsAsync(id)).Variables);
        await _host
            .BudgetCheck.Received(1)
            .CheckAsync(
                Arg.Is<S7PlusDataSource>(s => s.VariableEndpoints.Count == 2),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task AddVariables_Unreachable_SavedWithWarning()
    {
        DataSourceId id = (await CreateAsync()).Value;
        BudgetAnswers(Result.Success(new PollBudgetCheck(WasChecked: false, UNREACHABLE)));

        Result<AddS7PlusVariablesOutcome> added = await _host.SendAsync(
            new AddS7PlusDataSourceVariablesCommand(
                id,
                [new("dbD_Recipe.Recipe.Steps[0]", "First step"), new("DB.B")]
            )
        );

        Assert.True(added.IsSuccess, string.Join("; ", added.Errors));
        Assert.Equal(new AddS7PlusVariablesOutcome(2, UNREACHABLE), added.Value);
        IReadOnlyList<DataSourceVariableDetails> variables = (await DetailsAsync(id)).Variables;
        Assert.Equal(["DB.B", "dbD_Recipe.Recipe.Steps[0]"], variables.Select(v => v.Path));
        Assert.Equal("First step", variables.Single(v => v.Path == "dbD_Recipe.Recipe.Steps[0]").Name);
        Assert.Equal("B", variables.Single(v => v.Path == "DB.B").Name);
    }

    [Fact]
    public async Task AddVariables_OnlyExistingPaths_AddsNothingWithoutCheck()
    {
        DataSourceId id = (await CreateAsync()).Value;
        await _host.SendAsync(new AddS7PlusDataSourceVariablesCommand(id, [new("DB.A")]));
        _host.BudgetCheck.ClearReceivedCalls();

        Result<AddS7PlusVariablesOutcome> added = await _host.SendAsync(
            new AddS7PlusDataSourceVariablesCommand(id, [new("DB.A")])
        );

        Assert.Equal(new AddS7PlusVariablesOutcome(0, null), added.Value);
        await _host.BudgetCheck.DidNotReceiveWithAnyArgs().CheckAsync(default!, Ct);
    }

    [Fact]
    public async Task RemoveVariable_S7Plus_Removes()
    {
        DataSourceId id = (await CreateAsync()).Value;
        await _host.SendAsync(new AddS7PlusDataSourceVariablesCommand(id, [new("DB.A"), new("DB.B")]));
        DataSourceVariableId a = (await DetailsAsync(id)).Variables.Single(v => v.Path == "DB.A").Id;

        Result removed = await _host.SendAsync(new RemoveDataSourceVariableCommand(id, a));

        Assert.True(removed.IsSuccess, string.Join("; ", removed.Errors));
        Assert.Equal(["DB.B"], (await DetailsAsync(id)).Variables.Select(v => v.Path));
    }

    [Fact]
    public async Task GetDataSources_ListsS7PlusKindAndHost()
    {
        DataSourceId id = (await CreateAsync()).Value;
        await _host.SendAsync(new AddS7PlusDataSourceVariablesCommand(id, [new("DB.A")]));

        DataSourceSummary summary = Assert.Single(await _host.QueryAsync(new GetDataSourcesQuery()));

        Assert.Equal("S7comm-Plus", summary.Kind);
        Assert.Equal("192.168.2.150", summary.Endpoint);
        Assert.Equal(1, summary.VariableCount);
    }

    [Fact]
    public async Task GetConnection_ReturnsConfigurationWithPassword()
    {
        DataSourceId id = (await CreateAsync()).Value;

        Result<S7PlusDataSourceConfiguration> connection = await _host.QueryAsync(
            new GetS7PlusDataSourceConnectionQuery(id)
        );

        Assert.True(connection.IsSuccess);
        Assert.Equal("192.168.2.150", connection.Value.Host);
        Assert.Equal(S7PlusSecurityMode.Tls, connection.Value.SecurityMode);
        Assert.Equal("operator", connection.Value.UserName);
        Assert.Equal("s3cret", connection.Value.Password.Value);
    }

    [Fact]
    public async Task GetConnection_Unknown_NotFound()
    {
        Result<S7PlusDataSourceConfiguration> connection = await _host.QueryAsync(
            new GetS7PlusDataSourceConnectionQuery(DataSourceId.New())
        );

        Assert.Equal(ResultStatus.NotFound, connection.Status);
    }

    [Fact]
    public void CommandToString_OmitsPassword()
    {
        CreateS7PlusDataSourceCommand create = new(
            "Press 1",
            "plc",
            S7PlusSecurityMode.Auto,
            "operator",
            "s3cret",
            Poll,
            Max
        );
        UpdateS7PlusDataSourceCommand update = new(
            DataSourceId.New(),
            1,
            "Press 1",
            "plc",
            S7PlusSecurityMode.Auto,
            "operator",
            "s3cret",
            Poll,
            Max
        );

        Assert.DoesNotContain("s3cret", create.ToString());
        Assert.Contains("operator", create.ToString());
        Assert.DoesNotContain("s3cret", update.ToString());
        Assert.Contains("operator", update.ToString());
    }
}
