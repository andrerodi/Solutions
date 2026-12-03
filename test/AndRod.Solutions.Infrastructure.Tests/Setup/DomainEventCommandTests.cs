using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataSources.OpcUa.AddOpcUaDataSourceVariables;
using AndRod.Solutions.Application.DataSources.OpcUa.CreateOpcUaDataSource;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.Persistence;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.Tests.Setup;

/// <summary>Domain events through real commands: TransactionBehavior, the dispatch interceptor and DI scopes.</summary>
public sealed class DomainEventCommandTests : IAsyncDisposable
{
    private readonly List<DataSourceVariableAddedDomainEvent> _received = [];
    private readonly MediatorTestHost _host;

    // The first event makes the handler send another command from its own scope.
    private bool _sendFollowUp = true;

    public DomainEventCommandTests() =>
        _host = new MediatorTestHost(services =>
            services.AddScoped<INotificationHandler<DataSourceVariableAddedDomainEvent>>(sp => new Handler(
                this,
                sp.GetRequiredService<ISender>()
            ))
        );

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task SucceededCommand_HandlerReceivesEventAndCanSendCommands()
    {
        DataSourceId id = (
            await _host.SendAsync(new CreateOpcUaDataSourceCommand("Line 1", "opc.tcp://plc:4840", "None", null, null))
        ).Value;

        Result<int> added = await _host.SendAsync(new AddOpcUaDataSourceVariablesCommand(id, [new("ns=2;s=A")]));

        Assert.True(added.IsSuccess, string.Join("; ", added.Errors));
        Assert.Equal(2, _received.Count);
        await using AppDbContext db = _host.Db.CreateContext();
        OpcUaDataSource source = await db.DataSources.OfType<OpcUaDataSource>().SingleAsync(s => s.Id == id, Ct);
        Assert.Equal(["ns=2;s=A", "ns=2;s=FollowUp"], source.VariableEndpoints.Select(v => v.Path).Order());
    }

    [Fact]
    public async Task FailedCommand_PublishesNothing()
    {
        Result<int> added = await _host.SendAsync(
            new AddOpcUaDataSourceVariablesCommand(DataSourceId.New(), [new("ns=2;s=A")])
        );

        Assert.False(added.IsSuccess);
        Assert.Empty(_received);
    }

    private sealed class Handler(DomainEventCommandTests test, ISender sender)
        : INotificationHandler<DataSourceVariableAddedDomainEvent>
    {
        public async ValueTask Handle(DataSourceVariableAddedDomainEvent notification, CancellationToken ct)
        {
            test._received.Add(notification);
            if (!test._sendFollowUp)
            {
                return;
            }

            test._sendFollowUp = false;
            Result<int> followUp = await sender.Send(
                new AddOpcUaDataSourceVariablesCommand(
                    notification.SourceId,
                    [new NewDataSourceVariable("ns=2;s=FollowUp")]
                ),
                ct
            );
            Assert.True(followUp.IsSuccess, string.Join("; ", followUp.Errors));
        }
    }
}
