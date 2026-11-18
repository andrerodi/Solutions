using AndRod.Solutions.Base.Domain.ValueObjects;
using Ardalis.Result;
using NSubstitute;

namespace AndRod.Solutions.Base.Tests.Domain.ValueObjects;

public class PasswordHashTests
{
    private readonly IPasswordHasher _hasher = Substitute.For<IPasswordHasher>();

    [Fact]
    public void Create_ValidPassword_StoresHasherOutput()
    {
        _hasher.Hash("secret").Returns("hashed");

        Result<PasswordHash> result = PasswordHash.Create("secret", _hasher);

        Assert.True(result.IsSuccess);
        Assert.Equal("hashed", result.Value.Value);
    }

    [Fact]
    public void Create_NullPassword_ReturnsInvalidAndDoesNotHash()
    {
        Result<PasswordHash> result = PasswordHash.Create(null!, _hasher);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        ValidationError error = Assert.Single(result.ValidationErrors);
        Assert.Equal("Password is required.", error.ErrorMessage);
        _hasher.DidNotReceiveWithAnyArgs().Hash(default!);
    }

    [Fact]
    public void Create_EmptyPassword_ReturnsInvalidPointingToEmptyAndDoesNotHash()
    {
        Result<PasswordHash> result = PasswordHash.Create(string.Empty, _hasher);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Contains(
            result.ValidationErrors,
            e =>
                e.ErrorMessage
                == "Password must not be empty. Use PasswordHash.Empty for an intentionally empty password."
        );
        _hasher.DidNotReceiveWithAnyArgs().Hash(default!);
    }

    [Fact]
    public void Empty_HasEmptyValueAndIsASingleton()
    {
        Assert.Equal(string.Empty, PasswordHash.Empty.Value);
        Assert.Same(PasswordHash.Empty, PasswordHash.Empty);
        Assert.Equal(PasswordHash.Empty, PasswordHash.FromHash(string.Empty));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Matches_DelegatesToHasher(bool verified)
    {
        _hasher.Verify("secret", "hashed").Returns(verified);

        Assert.Equal(verified, PasswordHash.FromHash("hashed").Matches("secret", _hasher));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Empty_MatchesMissingPassword_WithoutCallingHasher(string? input)
    {
        Assert.True(PasswordHash.Empty.Matches(input, _hasher));
        _hasher.DidNotReceiveWithAnyArgs().Verify(default!, default!);
    }

    [Fact]
    public void Empty_RejectsSuppliedPassword_WithoutCallingHasher()
    {
        Assert.False(PasswordHash.Empty.Matches("secret", _hasher));
        _hasher.DidNotReceiveWithAnyArgs().Verify(default!, default!);
    }

    [Fact]
    public void NonEmptyHash_RejectsNullPassword_WithoutCallingHasher()
    {
        Assert.False(PasswordHash.FromHash("hashed").Matches(null, _hasher));
        _hasher.DidNotReceiveWithAnyArgs().Verify(default!, default!);
    }

    [Fact]
    public void IsEmpty_IsTrueOnlyForEmpty()
    {
        Assert.True(PasswordHash.Empty.IsEmpty);
        Assert.False(PasswordHash.FromHash("hashed").IsEmpty);
    }

    [Fact]
    public void FromHash_SameValue_AreEqual()
    {
        Assert.Equal(PasswordHash.FromHash("hashed"), PasswordHash.FromHash("hashed"));
    }

    [Fact]
    public void ToString_DoesNotLeakHash()
    {
        Assert.Equal("***", PasswordHash.FromHash("hashed").ToString());
    }
}

public class Argon2PasswordHasherTests
{
    private readonly Argon2PasswordHasher _hasher = new();

    [Fact]
    public void Hash_ProducesArgon2idEncodedHash()
    {
        string hash = _hasher.Hash("secret");

        Assert.StartsWith("$argon2id$", hash);
        Assert.DoesNotContain("secret", hash);
    }

    [Fact]
    public void Hash_SamePasswordTwice_UsesDifferentSalts()
    {
        Assert.NotEqual(_hasher.Hash("secret"), _hasher.Hash("secret"));
    }

    [Fact]
    public void Verify_CorrectAndWrongPassword()
    {
        string hash = _hasher.Hash("secret");

        Assert.True(_hasher.Verify("secret", hash));
        Assert.False(_hasher.Verify("wrong", hash));
    }

    [Fact]
    public void Empty_WithRealHasher_MatchesOnlyEmptyPassword()
    {
        Assert.True(PasswordHash.Empty.Matches(string.Empty, _hasher));
        Assert.False(PasswordHash.Empty.Matches("secret", _hasher));
    }

    [Fact]
    public void PasswordHash_RoundTripsWithRealHasher()
    {
        PasswordHash hash = PasswordHash.Create("secret", _hasher).Value;

        Assert.True(hash.Matches("secret", _hasher));
        Assert.False(hash.Matches("wrong", _hasher));
    }
}
