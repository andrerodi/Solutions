using AndRod.Solutions.Domain.DataTargets;

namespace AndRod.Solutions.Application.DataTargets;

/// <summary>
/// Creates <see cref="IDataTargetPublisher"/>s for one kind of <see cref="DataTarget"/>.
/// Each protocol project registers one; <see cref="DataTargetPublisherProvider"/> picks the matching one.
/// </summary>
public interface IDataTargetPublisherFactory
{
    /// <summary>Whether this factory can create a publisher for <paramref name="target"/>.</summary>
    bool CanCreate(DataTarget target);

    /// <summary>Creates a new, not yet connected publisher for <paramref name="target"/>.</summary>
    /// <exception cref="ArgumentException"><see cref="CanCreate"/> returns <c>false</c> for <paramref name="target"/>.</exception>
    IDataTargetPublisher Create(DataTarget target);
}
