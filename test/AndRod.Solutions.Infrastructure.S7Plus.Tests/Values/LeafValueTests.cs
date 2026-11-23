using AndRod.Solutions.Infrastructure.S7Plus.Values;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Values;

public class LeafValueTests
{
    [Fact]
    public void AreEqual_SameScalar_True()
    {
        Assert.True(LeafValue.AreEqual(LeafValue.Ok(42), LeafValue.Ok(42)));
        Assert.False(LeafValue.AreEqual(LeafValue.Ok(42), LeafValue.Ok(43)));
    }

    [Fact]
    public void AreEqual_ArraysElementwise_True()
    {
        Assert.True(LeafValue.AreEqual(LeafValue.Ok(new[] { 1, 2, 3 }), LeafValue.Ok(new[] { 1, 2, 3 })));
        Assert.False(LeafValue.AreEqual(LeafValue.Ok(new[] { 1, 2, 3 }), LeafValue.Ok(new[] { 1, 2, 4 })));
    }

    [Fact]
    public void AreEqual_NaNStaysNaN_IsEqual()
    {
        Assert.True(LeafValue.AreEqual(LeafValue.Ok(double.NaN), LeafValue.Ok(double.NaN)));
    }

    [Fact]
    public void AreEqual_SameValueDifferentStatus_False()
    {
        Assert.False(LeafValue.AreEqual(LeafValue.Ok(null), LeafValue.Bad("not read")));
        Assert.False(LeafValue.AreEqual(LeafValue.Bad("a"), LeafValue.Bad("b")));
    }

    [Fact]
    public void Ok_ClonesArray_LaterMutationNotVisible()
    {
        int[] source = [1, 2, 3];
        LeafValue leaf = LeafValue.Ok(source);

        source[0] = 99;

        Assert.Equal(new[] { 1, 2, 3 }, (int[])leaf.Value!);
    }
}
