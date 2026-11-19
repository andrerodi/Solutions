using System.Reflection;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;

namespace AndRod.Solutions.Application.Behaviors;

/// <summary>
/// Runs every <see cref="IValidator{T}"/> registered for a message before its handler. If one fails,
/// the handler is not called and the caller gets <see cref="ResultStatus.Invalid"/> with all errors.
/// </summary>
/// <remarks>
/// Messages without a validator pass through. Messages whose response is not an Ardalis
/// <see cref="Result"/> or <see cref="Result{T}"/> get a <see cref="ValidationException"/> instead.
/// </remarks>
public sealed class ValidationBehavior<TMessage, TResponse>(IEnumerable<IValidator<TMessage>> validators)
    : IPipelineBehavior<TMessage, TResponse>
    where TMessage : notnull, IMessage
{
    private readonly IValidator<TMessage>[] _validators = [.. validators];

    public async ValueTask<TResponse> Handle(
        TMessage message,
        MessageHandlerDelegate<TMessage, TResponse> next,
        CancellationToken cancellationToken
    )
    {
        if (_validators.Length == 0)
        {
            return await next(message, cancellationToken);
        }

        List<ValidationFailure> failures = [];

        // Sequential on purpose: async validators may share the request's DbContext.
        foreach (IValidator<TMessage> validator in _validators)
        {
            ValidationResult result = await validator.ValidateAsync(message, cancellationToken);
            failures.AddRange(result.Errors);
        }

        if (failures.Count == 0)
        {
            return await next(message, cancellationToken);
        }

        return InvalidResult.Create is { } create
            ? create(new ValidationResult(failures).AsErrors())
            : throw new ValidationException(failures);
    }

    /// <summary>Builds <c>Result.Invalid(errors)</c> or <c>Result&lt;T&gt;.Invalid(errors)</c> for <typeparamref name="TResponse"/>.</summary>
    private static class InvalidResult
    {
        public static readonly Func<List<ValidationError>, TResponse>? Create = Build();

        private static Func<List<ValidationError>, TResponse>? Build()
        {
            Type type = typeof(TResponse);

            if (type == typeof(Result))
            {
                return errors => (TResponse)(object)Result.Invalid(errors);
            }

            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Result<>))
            {
                return null;
            }

            MethodInfo invalid = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m =>
                    m.Name == nameof(Result.Invalid)
                    && m.GetParameters() is [{ ParameterType: var p }]
                    && p == typeof(IEnumerable<ValidationError>)
                );

            Func<IEnumerable<ValidationError>, TResponse> factory =
                invalid.CreateDelegate<Func<IEnumerable<ValidationError>, TResponse>>();

            return errors => factory(errors);
        }
    }
}
