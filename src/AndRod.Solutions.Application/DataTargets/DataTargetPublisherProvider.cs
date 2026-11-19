using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;

namespace AndRod.Solutions.Application.DataTargets;

/// <summary>
/// Creates the <see cref="IDataTargetPublisher"/> for any <see cref="DataTarget"/> by picking the
/// registered <see cref="IDataTargetPublisherFactory"/> that supports it.
/// </summary>
public sealed class DataTargetPublisherProvider(IEnumerable<IDataTargetPublisherFactory> factories)
{
    private readonly IReadOnlyList<IDataTargetPublisherFactory> _factories = [.. factories];

    /// <summary>
    /// Creates a new <see cref="IDataTargetPublisher"/> for the given <paramref name="target"/>.
    /// The publisher is not yet connected to the target.
    /// </summary>
    /// <returns>
    /// A new, not yet connected publisher, or <see cref="ResultStatus.Error"/> if no registered factory
    /// supports the type of <paramref name="target"/>.
    /// </returns>
    public Result<IDataTargetPublisher> Create(DataTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        IDataTargetPublisherFactory? factory = _factories.FirstOrDefault(f => f.CanCreate(target));

        return factory is null
            ? Result.Error(
                $"No publisher is registered for data targets of type '{target.GetType().Name}'."
            )
            : Result.Success(factory.Create(target));
    }
}
