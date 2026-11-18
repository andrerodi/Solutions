using AndRod.Solutions.Domain.DataSources;

namespace AndRod.Solutions.Application.DataSources;

/// <summary>
/// Creates <see cref="IDataSourceConnector"/>s for one kind of <see cref="DataSource"/>.
/// Each protocol project registers one; <see cref="DataSourceConnectorProvider"/> picks the matching one.
/// </summary>
public interface IDataSourceConnectorFactory
{
    /// <summary>Whether this factory can create a connector for <paramref name="source"/>.</summary>
    bool CanCreate(DataSource source);

    /// <summary>Creates a new, not yet connected connector for <paramref name="source"/>.</summary>
    /// <exception cref="ArgumentException"><see cref="CanCreate"/> returns <c>false</c> for <paramref name="source"/>.</exception>
    IDataSourceConnector Create(DataSource source);
}
