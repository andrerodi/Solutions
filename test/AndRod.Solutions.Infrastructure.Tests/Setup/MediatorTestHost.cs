using AndRod.Solutions.Application.DependencyInjection;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Domain.DependencyInjection;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Tests.Persistence;
using Mediator;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.Tests.Setup;

/// <summary>
/// The real mediator (with the validation pipeline) over a real SQLite database; each message runs in a scope of
/// its own, as the web app sends them.
/// </summary>
public sealed class MediatorTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    public MediatorTestHost()
    {
        ServiceCollection services = new();
        services.AddBase().AddDomainServices().AddApplicationServices();
        services.AddScoped(_ => Db.CreateContext());
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        _provider = services.BuildServiceProvider(validateScopes: true);
    }

    public SqliteDb Db { get; } = new();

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
