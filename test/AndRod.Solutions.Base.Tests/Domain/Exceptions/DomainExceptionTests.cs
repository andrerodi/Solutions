using AndRod.Solutions.Base.Tests.TestDoubles;

namespace AndRod.Solutions.Base.Tests.Domain.Exceptions;

public class DomainExceptionTests
{
    [Fact]
    public void Constructor_SetsMessage()
    {
        Assert.Equal("broken", new TestDomainException("broken").Message);
    }

    [Fact]
    public void Constructor_SetsInnerException()
    {
        InvalidOperationException inner = new();

        TestDomainException ex = new("broken", inner);

        Assert.Equal("broken", ex.Message);
        Assert.Same(inner, ex.InnerException);
    }
}
