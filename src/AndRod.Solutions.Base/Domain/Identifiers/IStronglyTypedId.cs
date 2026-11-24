using Vogen;

namespace AndRod.Solutions.Base.Domain.Identifiers;

/// <summary>
/// Non-generic marker for strongly typed identifiers. Useful for
/// infrastructure code (serializers, ORM converters) that has to handle ids
/// without knowing the concrete id type.
/// </summary>
public interface IStronglyTypedId
{
    /// <summary>The underlying primitive value, boxed.</summary>
    object Value { get; }

    /// <summary>
    /// <c>false</c> for an id created via <c>default</c> or by an ORM/serializer
    /// that has not assigned a value yet. Uninitialized ids are never equal to anything.
    /// </summary>
    bool IsInitialized();
}

/// <summary>
/// A strongly typed identifier wrapping a primitive value.
/// </summary>
/// <remarks>
/// Ids are generated with Vogen, which already provides <c>Value</c>, <c>From</c> and
/// <c>IsInitialized()</c>. Persistence converters are registered in Infrastructure,
/// so the domain only opts into JSON:
/// <code>
/// [ValueObject&lt;Guid&gt;(conversions: Conversions.SystemTextJson)]
/// public readonly partial struct OrderId : IStronglyTypedId&lt;OrderId, Guid&gt;
/// {
///     public static OrderId New() => From(Guid.CreateVersion7());
/// }
/// </code>
/// </remarks>
/// <typeparam name="TSelf">The id type itself (curiously recurring pattern), so <see cref="New"/> returns it unboxed.</typeparam>
/// <typeparam name="TValue">The underlying primitive type (Guid, int, long, string, ...).</typeparam>
public interface IStronglyTypedId<TSelf, out TValue> : IStronglyTypedId
    where TSelf : struct, IStronglyTypedId<TSelf, TValue>
    where TValue : notnull
{
    /// <summary>The underlying primitive value.</summary>
    new TValue Value { get; }

    object IStronglyTypedId.Value => Value;

    /// <summary>Creates a new, initialized id. Ids are always generated client-side, never by the database.</summary>
    static abstract TSelf New();
}

public static class ValidationHelper
{
    public static Validation Validate<T>(this Guid input)
        where T : IStronglyTypedId
    {
        bool isValid = input != Guid.Empty;
        return isValid ? Validation.Ok : Validation.Invalid($"{typeof(T).Name} cannot be empty.");
    }
}
