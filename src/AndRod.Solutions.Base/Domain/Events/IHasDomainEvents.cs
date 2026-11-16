namespace AndRod.Solutions.Base.Domain.Events;

/// <summary>
/// An object that records domain events to be dispatched later.
/// </summary>
public interface IHasDomainEvents
{
    /// <summary>
    /// Dequeues all domain events that have been raised by the aggregate root.
    /// </summary>
    /// <returns>A one time only enumerable of domain events.</returns>
    IEnumerable<IDomainEvent> DequeueDomainEvents();
}
