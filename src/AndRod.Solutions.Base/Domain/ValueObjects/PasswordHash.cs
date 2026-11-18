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
    /// <summary>
    /// Represents an empty password hash, which can be used as a default or placeholder value.
    /// </summary>
    public static readonly PasswordHash Empty = new(string.Empty);

    /// <summary>
    /// Gets the hashed password value. This property is read-only and
    /// is set during the creation of the PasswordHash instance.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Gets whether this is <see cref="Empty"/>, meaning no password is required.
    /// </summary>
    public bool IsEmpty => Value.Length == 0;

    private PasswordHash(string value)
    {
        Value = value;
    }

    /// <summary>
    /// Creates a new instance of the PasswordHash class by hashing the provided plain password using the specified password hasher.
    /// </summary>
    /// <param name="plainPassword">The plain text password to be hashed.</param>
    /// <param name="hasher">An implementation of the IPasswordHasher interface used to
    /// hash the plain password.</param>
    /// <returns>A Result containing the PasswordHash instance if successful, or validation errors if the plain password does not meet the required criteria.</returns>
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

    /// <summary>
    /// Verifies whether the provided plain password matches the stored hashed password using the specified password hasher.
    /// For <see cref="Empty"/> (no password required) only a <see langword="null"/> or empty password matches.
    /// </summary>
    /// <param name="plainPassword">The plain text password to verify.</param>
    /// <param name="hasher">An implementation of the IPasswordHasher interface used to verify the plain password against the stored hash. Not called for <see cref="Empty"/>.</param>
    /// <returns><see langword="true"/> if the plain password matches the stored hash; otherwise, <see langword="false"/></returns>
    public bool Matches(string? plainPassword, IPasswordHasher hasher)
    {
        // "No password required" only matches "no password given"; a supplied password is
        // rejected so an accidental Empty never silently accepts arbitrary credentials.
        // The hasher is not called: it cannot parse an empty hash.
        if (IsEmpty)
        {
            return string.IsNullOrEmpty(plainPassword);
        }

        if (plainPassword is null)
        {
            return false;
        }

        return hasher.Verify(plainPassword, Value);
    }

    /// <summary>
    /// Returns only a masked representation of the password hash to avoid leaking sensitive information into logs or other outputs.
    /// </summary>
    /// <returns>A string containing a masked representation of the password hash.</returns>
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
            // Null is handled in PreValidate: FluentValidation throws on a null root model.
            // An intentionally empty password must use PasswordHash.Empty instead of Create("").
            RuleFor(x => x)
                .NotEmpty()
                .WithMessage(
                    $"Password must not be empty. Use {nameof(PasswordHash)}.{nameof(Empty)} for an intentionally empty password."
                );
        }

        protected override bool PreValidate(
            ValidationContext<string> context,
            ValidationResult result
        )
        {
            if (context.InstanceToValidate is null)
            {
                result.Errors.Add(new ValidationFailure(string.Empty, "Password is required."));
                return false;
            }

            return true;
        }
    }
}
