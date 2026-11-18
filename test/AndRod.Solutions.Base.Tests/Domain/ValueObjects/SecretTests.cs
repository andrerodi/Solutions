using AndRod.Solutions.Base.Domain.ValueObjects;
using Ardalis.Result;

namespace AndRod.Solutions.Base.Tests.Domain.ValueObjects;

public class SecretTests
{
    [Fact]
    public void Create_ValidPlainText_KeepsValue()
    {
        Result<Secret> result = Secret.Create("s3cret");

        Assert.True(result.IsSuccess);
        Assert.Equal("s3cret", result.Value.Value);
        Assert.False(result.Value.IsEmpty);
    }

    [Fact]
    public void Create_Null_ReturnsInvalid()
    {
        Result<Secret> result = Secret.Create(null!);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        ValidationError error = Assert.Single(result.ValidationErrors);
        Assert.Equal("Secret is required.", error.ErrorMessage);
    }

    [Fact]
    public void Create_Empty_ReturnsInvalidPointingToEmpty()
    {
        Result<Secret> result = Secret.Create(string.Empty);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Contains(
            result.ValidationErrors,
            e =>
                e.ErrorMessage
                == "Secret must not be empty. Use Secret.Empty for an intentionally empty secret."
        );
    }

    [Fact]
    public void Empty_HasEmptyValueAndIsEmpty()
    {
        Assert.Equal(string.Empty, Secret.Empty.Value);
        Assert.True(Secret.Empty.IsEmpty);
    }

    [Fact]
    public void Rehydrate_EmptyString_ReturnsEmptySingleton()
    {
        Assert.Same(Secret.Empty, Secret.Rehydrate(string.Empty));
    }

    [Fact]
    public void Rehydrate_Value_EqualsCreatedSecret()
    {
        Assert.Equal(Secret.Create("s3cret").Value, Secret.Rehydrate("s3cret"));
    }

    [Fact]
    public void Rehydrate_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Secret.Rehydrate(null!));
    }

    [Fact]
    public void ToString_DoesNotLeakValue()
    {
        Secret secret = Secret.Create("s3cret").Value;

        Assert.Equal("***", secret.ToString());
        Assert.DoesNotContain("s3cret", $"{secret}");
    }
}
