using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Tests.TestDoubles;
using FluentValidation.Results;

namespace AndRod.Solutions.Base.Tests.Domain.Validators;

public class EntityValidatorTests
{
    private readonly EntityValidator _validator = new();

    [Fact]
    public void InitializedId_IsValid()
    {
        ValidationResult result = _validator.Validate(new TestEntity(TestId.New()));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void UninitializedId_IsInvalid()
    {
        ValidationResult result = _validator.Validate(new TestEntity());

        ValidationFailure failure = Assert.Single(result.Errors);
        Assert.Contains("TestEntity", failure.ErrorMessage);
    }
}

public class AggregateRootValidatorTests
{
    private readonly AggregateRootValidator _validator = new(new EntityValidator());

    [Fact]
    public void InitializedId_IsValid()
    {
        Assert.True(_validator.Validate(new TestAggregate(TestId.New())).IsValid);
    }
}
