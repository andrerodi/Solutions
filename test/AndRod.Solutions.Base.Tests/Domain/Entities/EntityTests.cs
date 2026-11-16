using AndRod.Solutions.Base.Tests.TestDoubles;
using Ardalis.Result;
using FluentValidation;

namespace AndRod.Solutions.Base.Tests.Domain.Entities;

public class EntityTests
{
    [Fact]
    public void Constructor_WithUninitializedId_Throws()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new TestEntity(TestId.Uninitialized));

        Assert.Equal("id", ex.ParamName);
    }

    [Fact]
    public void Constructor_WithInitializedId_SetsId()
    {
        TestId id = TestId.New();

        TestEntity entity = new(id);

        Assert.Equal(id, entity.Id);
    }

    [Fact]
    public void Equals_SameTypeAndId_ReturnsTrue()
    {
        TestId id = TestId.New();
        TestEntity left = new(id);
        TestEntity right = new(id);

        Assert.True(left.Equals(right));
        Assert.True(left == right);
        Assert.False(left != right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void Equals_DifferentIds_ReturnsFalse()
    {
        TestEntity left = new(TestId.New());
        TestEntity right = new(TestId.New());

        Assert.False(left.Equals(right));
        Assert.True(left != right);
    }

    [Fact]
    public void Equals_DifferentTypesWithSameId_ReturnsFalse()
    {
        TestId id = TestId.New();

        Assert.False(new TestEntity(id).Equals(new OtherTestEntity(id)));
    }

    [Fact]
    public void Equals_Null_ReturnsFalse()
    {
        TestEntity entity = new(TestId.New());

        Assert.False(entity.Equals(null));
        Assert.False(entity == null);
        Assert.True((TestEntity?)null == null);
    }

    [Fact]
    public void GetHashCode_UninitializedId_DoesNotThrowAndIsStable()
    {
        TestEntity entity = new();

        Assert.Equal(entity.GetHashCode(), entity.GetHashCode());
    }

    [Fact]
    public void ToString_ContainsTypeNameAndId()
    {
        TestId id = TestId.New();

        Assert.Equal($"TestEntity [Id={id}]", new TestEntity(id).ToString());
    }

    [Fact]
    public void Validate_NullValidator_Throws()
    {
        TestEntity entity = new(TestId.New());

        Assert.Throws<ArgumentNullException>(() => entity.Validate(null!));
    }

    [Fact]
    public void Validate_IncompatibleValidator_Throws()
    {
        TestEntity entity = new(TestId.New());

        Assert.Throws<ArgumentException>(() => entity.Validate(new InlineValidator<string>()));
    }

    [Fact]
    public void Validate_PassingValidator_ReturnsSuccess()
    {
        TestEntity entity = new(TestId.New());

        Result result = entity.Validate(new InlineValidator<TestEntity>());

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Validate_FailingValidator_ReturnsInvalidWithErrors()
    {
        TestEntity entity = new(TestId.New());
        InlineValidator<TestEntity> validator = new();
        validator.RuleFor(x => x.Id).Must(_ => false).WithMessage("boom");

        Result result = entity.Validate(validator);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        ValidationError error = Assert.Single(result.ValidationErrors);
        Assert.Equal("boom", error.ErrorMessage);
    }
}
