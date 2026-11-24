using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Events;
using AndRod.Solutions.Base.Domain.Exceptions;
using AndRod.Solutions.Base.Domain.Identifiers;
using AndRod.Solutions.Base.Domain.ValueObjects;
using Vogen;

namespace AndRod.Solutions.Base.Tests.TestDoubles;

[ValueObject<Guid>]
public readonly partial struct TestId : IStronglyTypedId<TestId, Guid>
{
    public static TestId New() => From(Guid.CreateVersion7());

    /// <summary>An uninitialized id, as an ORM or serializer would produce before assigning a value.</summary>
#pragma warning disable VOG025 // Deliberately bypassing Vogen to get an uninitialized id for tests.
    public static TestId Uninitialized => Activator.CreateInstance<TestId>();
#pragma warning restore VOG025
}

public sealed class TestEntity : Entity<TestId>
{
    public TestEntity(TestId id)
        : base(id) { }

    /// <summary>Mimics the ORM path, leaving the id uninitialized.</summary>
    public TestEntity() { }
}

public sealed class OtherTestEntity : Entity<TestId>
{
    public OtherTestEntity(TestId id)
        : base(id) { }
}

public sealed class TestAggregate : AggregateRoot<TestId>
{
    public TestAggregate(TestId id)
        : base(id) { }

    public void Raise(IDomainEvent domainEvent) => RaiseDomainEvent(domainEvent);
}

public sealed record TestDomainEvent(string Payload) : DomainEvent;

public sealed class Money(decimal amount, string currency) : ValueObject
{
    public decimal Amount { get; } = amount;
    public string Currency { get; } = currency;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Amount;
        yield return Currency;
    }
}

public sealed class OtherMoney(decimal amount, string currency) : ValueObject
{
    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return amount;
        yield return currency;
    }
}

public sealed class TestDomainException : DomainException
{
    public TestDomainException(string message)
        : base(message) { }

    public TestDomainException(string message, Exception innerException)
        : base(message, innerException) { }
}
