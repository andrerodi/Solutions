using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Application.DependencyInjection;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Domain.DependencyInjection;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Persistence.Events;
using AndRod.Solutions.Infrastructure.Tests.Persistence;
using Ardalis.Result;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AndRod.Solutions.Infrastructure.Tests.Setup;

/// <summary>
/// The real mediator (with the validation pipeline) over a real SQLite database; each message runs in a scope of
/// its own, as the web app sends them.
/// </summary>
public sealed class MediatorTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    /// <param name="configure">Adds further services, e.g. domain event handlers.</param>
    public MediatorTestHost(Action<IServiceCollection>? configure = null)
    {
        ServiceCollection services = new();
        services.AddLogging().AddBase().AddDomainServices().AddApplicationServices();
        // As AddInfrastructure does: domain events are dispatched after commit.
        services.AddScoped<DomainEventDispatchInterceptor>();
        services.AddScoped(sp => Db.CreateContext(sp.GetRequiredService<DomainEventDispatchInterceptor>()));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        // Infrastructure: the S7 PLC is not reachable from tests; by default every check passes.
        BudgetCheck
            .CheckAsync(default!, default)
            .ReturnsForAnyArgs(Result.Success(new PollBudgetCheck(WasChecked: true, Warning: null)));
        services.AddSingleton(BudgetCheck);
        configure?.Invoke(services);
        _provider = services.BuildServiceProvider(validateScopes: true);
    }

    public SqliteDb Db { get; } = new();

    /// <summary>The save-time poll budget check of S7 data sources; tests set what it answers.</summary>
    public IS7PlusPollBudgetCheck BudgetCheck { get; } = Substitute.For<IS7PlusPollBudgetCheck>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<TResponse> SendAsync<TResponse>(ICommand<TResponse> command)
    {
        await using AsyncServiceScope scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(command, Ct);
    }

    public async Task<TResponse> QueryAsync<TResponse>(IQuery<TResponse> query)
    {
        await using AsyncServiceScope scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(query, Ct);
    }

    /// <summary>Stores <paramref name="entities"/> directly, without the commands.</summary>
    public void Seed(params object[] entities)
    {
        using AppDbContext db = Db.CreateContext();
        db.AddRange(entities);
        db.SaveChanges();
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        Db.Dispose();
    }
}
