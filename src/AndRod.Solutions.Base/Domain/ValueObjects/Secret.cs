using System.Diagnostics;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;

namespace AndRod.Solutions.Base.Domain.ValueObjects;

/// <summary>
/// A credential the system must be able to read back in plain text, e.g. the password used to log in
/// to an external system (OPC UA server, message broker, ...).
/// </summary>
/// <remarks>
/// Unlike <see cref="PasswordHash"/> (one-way, for passwords this system verifies), a secret is kept
/// in plain text in memory and encrypted by the persistence layer before it is stored.
/// It never appears in <see cref="ToString"/>, logs or the debugger display.
/// </remarks>
[DebuggerDisplay("***")]
public sealed record Secret
{
    /// <summary>
    /// Represents "no secret required", e.g. anonymous access.
    /// </summary>
    public static readonly Secret Empty = new(string.Empty);

    /// <summary>
    /// Gets the plain text value of the secret.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Gets whether this is <see cref="Empty"/>, meaning no secret is required.
    /// </summary>
    public bool IsEmpty => Value.Length == 0;

    private Secret(string value)
    {
        Value = value;
    }

    /// <summary>
    /// Creates a secret from user input.
    /// </summary>
    /// <param name="plainText">The plain text secret.</param>
    /// <returns>
    /// The secret, or <see cref="ResultStatus.Invalid"/> if <paramref name="plainText"/> is null or empty.
    /// Use <see cref="Empty"/> for an intentionally empty secret.
    /// </returns>
    public static Result<Secret> Create(string plainText)
    {
        ValidationResult validationResult = PlainTextValidator.Instance.Validate(plainText);

        if (!validationResult.IsValid)
        {
            return Result.Invalid(validationResult.AsErrors());
        }

        return new Secret(plainText);
    }

    /// <summary>
    /// Rehydrates a secret from already decrypted, persisted data. An empty value yields <see cref="Empty"/>.
    /// Not for user input: use <see cref="Create"/> instead.
    /// </summary>
    public static Secret Rehydrate(string plainText)
    {
        ArgumentNullException.ThrowIfNull(plainText);

        return plainText.Length == 0 ? Empty : new Secret(plainText);
    }

    /// <summary>
    /// Returns only a masked representation so the secret never leaks into logs or other outputs.
    /// </summary>
    public override string ToString()
    {
        return "***";
    }

    /// <summary>
    /// Private so that DI does not resolve it; it only guards <see cref="Create"/>.
    /// </summary>
    private sealed class PlainTextValidator : AbstractValidator<string>
    {
        public static readonly PlainTextValidator Instance = new();

        public PlainTextValidator()
        {
            RuleFor(x => x)
                .NotEmpty()
                .WithMessage(
                    $"Secret must not be empty. Use {nameof(Secret)}.{nameof(Empty)} for an intentionally empty secret."
                );
        }

        // FluentValidation throws on a null root model, so null is reported here instead.
        protected override bool PreValidate(
            ValidationContext<string> context,
            ValidationResult result
        )
        {
            if (context.InstanceToValidate is null)
            {
                result.Errors.Add(new ValidationFailure(string.Empty, "Secret is required."));
                return false;
            }

            return true;
        }
    }
}
