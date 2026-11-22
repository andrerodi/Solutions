using Mediator;

namespace AndRod.Solutions.Web.Setup;

/// <summary>
/// Sends each command and query in a DI scope of its own, so each gets a fresh <c>IAppDbContext</c>.
/// </summary>
/// <remarks>
/// In Blazor Server a scope lives as long as the circuit, i.e. for as long as the tab is open. Sharing one
/// DbContext for that long would keep tracked entities across edits, return stale data and fail on concurrent
/// clicks, as a DbContext is not thread-safe.
/// </remarks>
public sealed class ScopedMediator(IServiceScopeFactory scopes)
{
    public async Task<TResponse> SendAsync<TResponse>(
        ICommand<TResponse> command,
        CancellationToken cancellationToken = default
    )
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(command, cancellationToken);
    }

    public async Task<TResponse> QueryAsync<TResponse>(
        IQuery<TResponse> query,
        CancellationToken cancellationToken = default
    )
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(query, cancellationToken);
    }
}
