using AndRod.Solutions.Base.Tests.TestDoubles;

namespace AndRod.Solutions.Base.Tests.Domain.ValueObjects;

public class ValueObjectTests
{
    [Fact]
    public void SameComponents_AreEqual()
    {
        Money left = new(10m, "EUR");
        Money right = new(10m, "EUR");

        Assert.True(left.Equals(right));
        Assert.True(left == right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Theory]
    [InlineData(10, "USD")]
    [InlineData(11, "EUR")]
    public void DifferentComponents_AreNotEqual(decimal amount, string currency)
    {
        Money left = new(10m, "EUR");
        Money right = new(amount, currency);

        Assert.False(left.Equals(right));
        Assert.True(left != right);
    }

    [Fact]
    public void DifferentTypesWithSameComponents_AreNotEqual()
    {
        Assert.False(new Money(10m, "EUR").Equals(new OtherMoney(10m, "EUR")));
    }

    [Fact]
    public void Null_IsHandled()
    {
        Money money = new(10m, "EUR");

        Assert.False(money.Equals(null));
        Assert.False(money == null);
        Assert.True((Money?)null == null);
    }
}
