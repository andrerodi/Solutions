using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;

namespace AndRod.Solutions.Base.Domain.Extensions;

public static class IEnumerableExtensions
{
    /// <summary>
    /// Determines whether a sequence of <see cref="IEntity{TId}"/> contains an entity with the specified id.
    /// </summary>
    /// <typeparam name="TId">The type of the entity id.</typeparam>
    /// <param name="source">The sequence of entities.</param>
    /// <param name="value">The id to locate in the sequence.</param>
    /// <returns><see langword="true"/>if the sequence contains an entity with the specified id; otherwise, <see langword="false"/>.</returns>
    public static bool Contains<TId>(this IEnumerable<IEntity<TId>> source, TId value)
        where TId : IStronglyTypedId
    {
        return source.Select(entity => entity.Id).Contains(value);
    }
}
