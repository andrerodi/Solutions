using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;

namespace AndRod.Solutions.Application.DataSources;

/// <summary>
/// Creates the <see cref="IDataSourceConnector"/> for any <see cref="DataSource"/> by picking the
/// registered <see cref="IDataSourceConnectorFactory"/> that supports it.
/// </summary>
public sealed class DataSourceConnectorProvider(IEnumerable<IDataSourceConnectorFactory> factories)
{
    private readonly IReadOnlyList<IDataSourceConnectorFactory> _factories = [.. factories];

    /// <summary>
    /// Creates a new <see cref="IDataSourceConnector"/> for the given <paramref name="source"/>.
    /// The connector is not yet connected to the data source.
    /// </summary>
    /// <returns>
    /// A new, not yet connected connector, or <see cref="ResultStatus.Error"/> if no registered factory
    /// supports the type of <paramref name="source"/>.
    /// </returns>
    public Result<IDataSourceConnector> Create(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        IDataSourceConnectorFactory? factory = _factories.FirstOrDefault(f => f.CanCreate(source));

        return factory is null
            ? Result.Error(
                $"No connector is registered for data sources of type '{source.GetType().Name}'."
            )
            : Result.Success(factory.Create(source));
    }
}
