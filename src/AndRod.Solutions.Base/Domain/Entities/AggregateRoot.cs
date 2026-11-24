using AndRod.Solutions.Base.Domain.Events;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;

namespace AndRod.Solutions.Base.Domain.Entities;

/// <summary>
/// Marks an entity as the root of an aggregate, i.e. the single entry point
/// through which the aggregate's consistency boundary is modified.
/// </summary>
public interface IAggregateRoot : IEntity, IHasDomainEvents
{
    /// <summary>
    /// Optimistic concurrency version of the whole aggregate (root and all child entities).
    /// Starts at 0 and is incremented by persistence on every save that changes any part of the aggregate.
    /// </summary>
    long Version { get; }
}

/// <inheritdoc cref="IAggregateRoot"/>
public interface IAggregateRoot<out TId> : IEntity<TId>, IAggregateRoot
    where TId : IStronglyTypedId;

/// <summary>
/// Base class for aggregate roots. Collects domain events raised during a
/// business operation so they can be dispatched after the aggregate is persisted.
/// </summary>
/// <typeparam name="TId">The strongly typed identifier (see <see cref="IStronglyTypedId"/>).</typeparam>
public abstract class AggregateRoot<TId> : Entity<TId>, IAggregateRoot<TId>
    where TId : struct, IStronglyTypedId, IEquatable<TId>
{
    private Queue<IDomainEvent>? _domainEvents;

    /// <inheritdoc />
    /// <remarks>Never set by domain code; persistence owns it (see the AggregateVersionInterceptor in Infrastructure).</remarks>
    public long Version { get; private set; }

    protected AggregateRoot(TId id)
        : base(id) { }

    /// <inheritdoc cref="Entity{TId}()"/>
    protected AggregateRoot() { }

    public IEnumerable<IDomainEvent> DequeueDomainEvents()
    {
        if (_domainEvents is null)
        {
            yield break;
        }

        while (_domainEvents.TryDequeue(out IDomainEvent? domainEvent))
        {
            yield return domainEvent;
        }
    }

    /// <summary>
    /// Raises a domain event to be dispatched after the aggregate is persisted.
    /// </summary>
    /// <param name="domainEvent">The domain event to raise.</param>
    protected void RaiseDomainEvent(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        _domainEvents ??= new Queue<IDomainEvent>();

        _domainEvents.Enqueue(domainEvent);
    }
}

internal sealed class AggregateRootValidator : AbstractValidator<IAggregateRoot>
{
    public AggregateRootValidator(IValidator<IEntity> entityValidator)
    {
        RuleFor(x => x).SetValidator(entityValidator);
    }
}
