using System.Runtime.CompilerServices;
using AndRod.Solutions.Base.Domain.Identifiers;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;

namespace AndRod.Solutions.Base.Domain.Entities;

/// <summary>
/// Non-generic marker for all entities. Useful for infrastructure code that
/// has to handle entities without knowing their identifier type.
/// </summary>
public interface IEntity
{
    /// <summary>
    /// Gets the strongly typed identifier of the entity (boxed).
    /// </summary>
    IStronglyTypedId Id { get; }

    /// <summary>
    /// Validates the entity and returns a <see cref="Result"/> indicating whether the validation was successful or not.
    /// </summary>
    /// <param name="validator">The validator to use for validation.</param>
    /// <returns>A <see cref="Result"/> indicating the validation result.</returns>
    Result Validate(IValidator validator);
}

/// <summary>
/// An object defined by its identity rather than its attributes.
/// The identity is assigned when the entity is created, never by the database.
/// </summary>
/// <typeparam name="TId">The strongly typed identifier.</typeparam>
public interface IEntity<out TId> : IEntity
    where TId : IStronglyTypedId
{
    /// <summary>
    /// Gets the strongly typed identifier of the entity.
    /// </summary>
    new TId Id { get; }
}

/// <summary>
/// Base class for entities. Two entities are equal when they are of the same
/// concrete type and share the same initialized identifier.
/// </summary>
/// <remarks>
/// <para>Domain code creates entities through <see cref="Entity{TId}(TId)"/> with <c>TId.New()</c>,
/// so every entity has its identity from the moment it exists.</para>
/// <para>EF Core rehydrates through the parameterless constructor and then writes the stored key
/// into the backing field of <see cref="Id"/>. <see cref="Id"/> is typed as <typeparamref name="TId"/>
/// (not an interface), so EF can map it as the key with the Vogen value converter registered in Infrastructure.</para>
/// </remarks>
/// <typeparam name="TId">The strongly typed identifier (a Vogen value object implementing <see cref="IStronglyTypedId{TSelf, TValue}"/>).</typeparam>
public abstract class Entity<TId> : IEntity<TId>, IEquatable<Entity<TId>>
    where TId : struct, IStronglyTypedId, IEquatable<TId>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Entity{TId}"/> class with the specified identifier.
    /// </summary>
    /// <exception cref="ArgumentException">The id is uninitialized.</exception>
    protected Entity(TId id)
    {
        if (!id.IsInitialized())
        {
            throw new ArgumentException($"{typeof(TId).Name} must be initialized.", nameof(id));
        }

        Id = id;
    }

    /// <summary>
    /// Parameterless constructor for EF Core / serializers only, which assign <see cref="Id"/> afterwards.
    /// Domain code must use <see cref="Entity{TId}(TId)"/>.
    /// </summary>
    protected Entity() { }

    public TId Id { get; private init; }

    IStronglyTypedId IEntity.Id => Id;

    public bool Equals(Entity<TId>? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        // Transient (uninitialized) entities are only equal to themselves.
        return GetType() == other.GetType()
            && Id.IsInitialized()
            && other.Id.IsInitialized()
            && Id.Equals(other.Id);
    }

    public override bool Equals(object? obj)
    {
        return obj is Entity<TId> other && Equals(other);
    }

    public override int GetHashCode()
    {
        // Reading an uninitialized Vogen id throws, so fall back to reference identity.
        return Id.IsInitialized()
            ? HashCode.Combine(GetType(), Id)
            : RuntimeHelpers.GetHashCode(this);
    }

    public override string ToString()
    {
        return $"{GetType().Name} [Id={Id}]";
    }

    public virtual Result Validate(IValidator validator)
    {
        ArgumentNullException.ThrowIfNull(validator);

        if (!validator.CanValidateInstancesOfType(GetType()))
        {
            throw new ArgumentException(
                $"{validator.GetType().Name} cannot validate {GetType().Name}.",
                nameof(validator)
            );
        }

        ValidationContext<object> context = new(this);
        ValidationResult validationResult = validator.Validate(context);

        return validationResult.IsValid
            ? Result.Success()
            : Result.Invalid(validationResult.AsErrors());
    }

    public static bool operator ==(Entity<TId>? left, Entity<TId>? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(Entity<TId>? left, Entity<TId>? right) => !(left == right);
}

internal sealed class EntityValidator : AbstractValidator<IEntity>
{
    public EntityValidator()
    {
        // NotEmpty() would only compare the boxed id to null; an uninitialized Vogen struct is never null.
        RuleFor(x => x.Id)
            .Must(id => id?.IsInitialized() == true)
            .WithMessage(x =>
                $"Id for type '{x.GetType().Name}' is required. Ensure that the entity is properly initialized and that the Id is set."
            );
    }
}
