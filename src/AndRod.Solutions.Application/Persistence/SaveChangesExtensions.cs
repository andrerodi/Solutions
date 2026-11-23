using Ardalis.Result;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Persistence;

internal static class SaveChangesExtensions
{
    /// <summary>The message of the <see cref="ResultStatus.Conflict"/> for a concurrent edit.</summary>
    internal const string CHANGED_CONCURRENTLY =
        "It was changed or deleted by someone else in the meantime. Reload it and try again.";

    /// <summary>
    /// Saves, and turns an aggregate that was changed since the expected version (see
    /// <see cref="IAppDbContext.ExpectVersion"/>) into a <see cref="ResultStatus.Conflict"/>.
    /// </summary>
    public static Task<Result> SaveAsync(this IAppDbContext db, CancellationToken cancellationToken) =>
        db.SaveCoreAsync(explainFailure: null, cancellationToken);

    /// <summary>
    /// Saves like <see cref="SaveAsync"/>, and also turns a name another request took between the handler's check
    /// and the save into a <see cref="ResultStatus.Conflict"/>.
    /// </summary>
    /// <param name="nameTaken">
    /// Whether another aggregate has the name now; asked only when the save fails, so the unique index is checked
    /// again rather than by provider error code.
    /// </param>
    /// <param name="nameConflict">The message if <paramref name="nameTaken"/> is true.</param>
    public static Task<Result> SaveUniquelyNamedAsync(
        this IAppDbContext db,
        Func<CancellationToken, Task<bool>> nameTaken,
        string nameConflict,
        CancellationToken cancellationToken
    ) => db.SaveCoreAsync(async ct => await nameTaken(ct) ? nameConflict : null, cancellationToken);

    /// <summary>
    /// Deletes a data source or data target with <paramref name="remove"/>, unless a route uses it: checked before,
    /// and again if the delete fails, e.g. because a route was created in the meantime.
    /// </summary>
    /// <param name="what">What is deleted, for the message, e.g. <c>Data source</c>.</param>
    /// <param name="routeNames">The names of the routes using it.</param>
    public static async Task<Result> DeleteUnusedAsync(
        this IAppDbContext db,
        string what,
        string name,
        Action remove,
        Func<CancellationToken, Task<List<string>>> routeNames,
        CancellationToken cancellationToken
    )
    {
        List<string> routes = await routeNames(cancellationToken);

        if (routes.Count > 0)
        {
            return Result.Conflict(InUse(what, name, routes));
        }

        remove();

        return await db.SaveCoreAsync(
            async ct => await routeNames(ct) is { Count: > 0 } now ? InUse(what, name, now) : null,
            cancellationToken
        );
    }

    /// <param name="explainFailure">
    /// Why a save failed with a <see cref="DbUpdateException"/>, as the message of a
    /// <see cref="ResultStatus.Conflict"/>; <c>null</c> if that is not why, and the exception is rethrown.
    /// </param>
    private static async Task<Result> SaveCoreAsync(
        this IAppDbContext db,
        Func<CancellationToken, Task<string?>>? explainFailure,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Conflict(CHANGED_CONCURRENTLY);
        }
        catch (DbUpdateException) when (explainFailure is not null)
        {
            if (await explainFailure(CancellationToken.None) is { } conflict)
            {
                return Result.Conflict(conflict);
            }

            throw;
        }
    }

    private static string InUse(string what, string name, IReadOnlyCollection<string> routes) =>
        $"{what} '{name}' is used by {(routes.Count == 1 ? "route" : "routes")} "
        + $"{string.Join(", ", routes.Order().Select(r => $"'{r}'"))}. Change or delete {(routes.Count == 1 ? "it" : "them")} first.";
}
