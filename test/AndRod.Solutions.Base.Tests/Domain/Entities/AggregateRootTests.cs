using AndRod.Solutions.Base.Domain.Events;
using AndRod.Solutions.Base.Tests.TestDoubles;

namespace AndRod.Solutions.Base.Tests.Domain.Entities;

public class AggregateRootTests
{
    [Fact]
    public void DequeueDomainEvents_NoEventsRaised_ReturnsEmpty()
    {
        TestAggregate aggregate = new(TestId.New());

        Assert.Empty(aggregate.DequeueDomainEvents());
    }

    [Fact]
    public void DequeueDomainEvents_ReturnsEventsInRaisedOrder()
    {
        TestAggregate aggregate = new(TestId.New());
        TestDomainEvent first = new("first");
        TestDomainEvent second = new("second");

        aggregate.Raise(first);
        aggregate.Raise(second);

        Assert.Equal<IDomainEvent>([first, second], aggregate.DequeueDomainEvents().ToList());
    }

    [Fact]
    public void DequeueDomainEvents_EmptiesTheQueue()
    {
        TestAggregate aggregate = new(TestId.New());
        aggregate.Raise(new TestDomainEvent("x"));

        _ = aggregate.DequeueDomainEvents().ToList();

        Assert.Empty(aggregate.DequeueDomainEvents());
    }

    [Fact]
    public void RaiseDomainEvent_Null_Throws()
    {
        TestAggregate aggregate = new(TestId.New());

        Assert.Throws<ArgumentNullException>(() => aggregate.Raise(null!));
    }

    [Fact]
    public void NewAggregate_StartsAtVersion0()
    {
        Assert.Equal(0, new TestAggregate(TestId.New()).Version);
    }
}
