using Ardalis.Result;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Persistence;

internal static class SaveChangesExtensions
{
    /// <summary>The message of the <see cref="ResultStatus.Conflict"/> for a concurrent edit.</summary>
    internal const string CHANGED_CONCURRENTLY =
        "It was changed or deleted by someone else in the meantime. Reload it and try again.";

    /// <summary>
    /// Saves, and turns the two errors a user can cause into <see cref="ResultStatus.Conflict"/>: an aggregate that
    /// was changed since the expected version (see <see cref="IAppDbContext.ExpectVersion"/>), and a name another
    /// request took between the handler's check and the save.
    /// </summary>
    /// <param name="nameTaken">
    /// Whether another aggregate has the name now; asked only when the save fails, so the unique index is checked
    /// again rather than by provider error code.
    /// </param>
    /// <param name="nameConflict">The message if <paramref name="nameTaken"/> is true.</param>
    public static async Task<Result> SaveUniquelyNamedAsync(
        this IAppDbContext db,
        Func<CancellationToken, Task<bool>> nameTaken,
        string nameConflict,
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
        catch (DbUpdateException)
        {
            if (await nameTaken(CancellationToken.None))
            {
                return Result.Conflict(nameConflict);
            }

            throw;
        }
    }

    /// <summary>Removes <paramref name="aggregate"/>, if no row references it meanwhile.</summary>
    /// <param name="stillReferencedBy">
    /// The names of the routes using it now; asked only when the delete fails, e.g. because a route was created
    /// between the handler's check and the delete.
    /// </param>
    /// <param name="describe">The message for those routes.</param>
    public static async Task<Result> DeleteUnreferencedAsync(
        this IAppDbContext db,
        Func<CancellationToken, Task<List<string>>> stillReferencedBy,
        Func<IReadOnlyCollection<string>, string> describe,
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
        catch (DbUpdateException)
        {
            List<string> routes = await stillReferencedBy(CancellationToken.None);

            if (routes.Count > 0)
            {
                return Result.Conflict(describe(routes));
            }

            throw;
        }
    }
}
