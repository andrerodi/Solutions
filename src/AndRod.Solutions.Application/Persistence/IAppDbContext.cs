using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AndRod.Solutions.Application.Persistence;

/// <summary>
/// The application's view of the database. Implemented by the <c>AppDbContext</c> in Infrastructure,
/// which owns the mapping; handlers query the sets with plain EF Core.
/// </summary>
public interface IAppDbContext
{
    /// <summary>
    /// Gets the <see cref="DbSet{TEntity}"/> of <see cref="DataSource"/> entities.
    /// </summary>
    DbSet<DataSource> DataSources { get; }

    /// <summary>
    /// Gets the <see cref="DbSet{TEntity}"/> of <see cref="DataTarget"/> entities.
    /// </summary>
    DbSet<DataTarget> DataTargets { get; }

    /// <summary>
    /// Gets the <see cref="DbSet{TEntity}"/> of <see cref="Route"/> entities.
    /// </summary>
    DbSet<Route> Routes { get; }

    /// <summary>
    /// Gets the database of this context, e.g. for transactions. Commands already run in one, see
    /// <see cref="Behaviors.TransactionBehavior{TCommand, TResponse}"/>.
    /// </summary>
    DatabaseFacade Database { get; }

    /// <summary>
    /// Declares which <see cref="IAggregateRoot.Version"/> the caller based its changes on, e.g. the version shown
    /// in an edit form. Saving then fails with <see cref="DbUpdateConcurrencyException"/> if the stored aggregate
    /// has changed since, even though it was loaded fresh.
    /// </summary>
    void ExpectVersion(IAggregateRoot aggregate, long expectedVersion);

    /// <summary>
    /// Saves all changes made in this context to the database asynchronously.
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe while waiting for the task to complete.</param>
    /// <returns>
    /// A task that represents the asynchronous save operation.
    /// The task result contains the number of state entries written to the database.
    /// </returns>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
