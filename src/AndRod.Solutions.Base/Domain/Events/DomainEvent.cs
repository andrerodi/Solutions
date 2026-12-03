using Mediator;

namespace AndRod.Solutions.Base.Domain.Events;

/// <summary>
/// Something that happened in the domain that domain experts care about.
/// Domain events are immutable and named in the past tense.
/// </summary>
public interface IDomainEvent : INotification
{
    /// <summary>
    /// A unique identifier for this event instance. This is useful for deduplication and correlation.
    /// </summary>
    Guid EventId { get; }

    /// <summary>
    /// The UTC timestamp when this event occurred. This is useful for ordering and auditing.
    /// </summary>
    DateTimeOffset OccurredOnUtc { get; }
}

/// <summary>
/// Convenience base record for domain events.
/// <c>EventId</c> and <c>OccurredOn</c> are set automatically but can be
/// overridden via object initializer (e.g. in tests or when rehydrating).
/// </summary>
public abstract record DomainEvent : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.CreateVersion7();

    public DateTimeOffset OccurredOnUtc { get; init; } = DateTimeOffset.UtcNow;
}
