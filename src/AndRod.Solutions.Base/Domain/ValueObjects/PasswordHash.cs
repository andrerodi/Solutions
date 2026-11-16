using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Isopoh.Cryptography.Argon2;

namespace AndRod.Solutions.Base.Domain.ValueObjects;

/// <summary>
/// Defines an interface for hashing and verifying passwords.
/// Implementations of this interface should provide secure methods for creating
/// password hashes and verifying plain text passwords against those hashes.
/// </summary>
public interface IPasswordHasher
{
    string Hash(string plainPassword);
    bool Verify(string plainPassword, string hash);
}

internal sealed class Argon2PasswordHasher : IPasswordHasher
{
    // OWASP minimum for Argon2id: m=19 MiB, t=2, p=1
    private const int MEMORY_COST_KIB = 19 * 1024;
    private const int TIME_COST = 2;
    private const int PARALLELISM = 1;

    public string Hash(string plainPassword)
    {
        return Argon2.Hash(
            plainPassword,
            timeCost: TIME_COST,
            memoryCost: MEMORY_COST_KIB,
            parallelism: PARALLELISM,
            type: Argon2Type.HybridAddressing
        ); // HybridAddressing = Argon2id
    }

    public bool Verify(string plainPassword, string hash)
    {
        return Argon2.Verify(hash, plainPassword); // reads the parameters from the hash string
    }
}

/// <summary>
/// Represents a hashed password value object that encapsulates
/// the logic for creating, validating, and verifying password hashes.
/// </summary>
public sealed record PasswordHash
{
    public string Value { get; }

    private PasswordHash(string value)
    {
        Value = value;
    }

    public static Result<PasswordHash> Create(string plainPassword, IPasswordHasher hasher)
    {
        ValidationResult validationResult = PlainStringPasswordValidator.Instance.Validate(
            plainPassword
        );

        if (!validationResult.IsValid)
        {
            return Result.Invalid(validationResult.AsErrors());
        }

        return new PasswordHash(hasher.Hash(plainPassword));
    }

    // For rehydrating from persistence (EF Core value converter, etc.)
    public static PasswordHash FromHash(string hash)
    {
        return new(hash);
    }

    public bool Matches(string plainPassword, IPasswordHasher hasher)
    {
        return hasher.Verify(plainPassword, Value);
    }

    public override string ToString()
    {
        return "***"; // never leak it into logs
    }

    /// <summary>
    /// A validator for plain string passwords, ensuring that they meet the required criteria before being hashed and stored.
    /// <remarks>
    /// This validator is private so that the DI doen't resolve it, and we don't want to expose it publicly. It is used internally within the PasswordHash class to validate plain passwords.
    /// </remarks>
    /// </summary>
    private sealed class PlainStringPasswordValidator : AbstractValidator<string>
    {
        public static readonly PlainStringPasswordValidator Instance = new();

        public PlainStringPasswordValidator()
        {
            RuleFor(x => x).NotNull().WithMessage("Password is required.");
        }
    }
}
