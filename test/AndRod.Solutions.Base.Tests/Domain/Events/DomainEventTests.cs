using AndRod.Solutions.Base.Tests.TestDoubles;

namespace AndRod.Solutions.Base.Tests.Domain.Events;

public class DomainEventTests
{
    [Fact]
    public void NewEvent_HasVersion7EventIdAndCurrentUtcTimestamp()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;

        TestDomainEvent domainEvent = new("payload");

        Assert.Equal(7, domainEvent.EventId.Version);
        Assert.InRange(domainEvent.OccurredOnUtc, before, DateTimeOffset.UtcNow);
        Assert.Equal(TimeSpan.Zero, domainEvent.OccurredOnUtc.Offset);
    }

    [Fact]
    public void NewEvents_HaveUniqueEventIds()
    {
        Assert.NotEqual(new TestDomainEvent("a").EventId, new TestDomainEvent("a").EventId);
    }

    [Fact]
    public void EventIdAndTimestamp_CanBeOverriddenForRehydration()
    {
        Guid id = Guid.NewGuid();
        DateTimeOffset occurred = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        TestDomainEvent domainEvent = new("payload") { EventId = id, OccurredOnUtc = occurred };

        Assert.Equal(id, domainEvent.EventId);
        Assert.Equal(occurred, domainEvent.OccurredOnUtc);
    }
}
