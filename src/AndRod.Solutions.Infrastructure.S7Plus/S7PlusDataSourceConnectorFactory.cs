using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Infrastructure.S7Plus;

/// <summary>Creates connectors that all share the pollers of the one <see cref="S7PlusPollerPool"/>.</summary>
internal sealed class S7PlusDataSourceConnectorFactory(
    S7PlusPollerPool pool,
    TimeProvider timeProvider,
    ILoggerFactory loggerFactory
) : IDataSourceConnectorFactory
{
    public bool CanCreate(DataSource source) => source is S7PlusDataSource;

    public IDataSourceConnector Create(DataSource source)
    {
        if (source is not S7PlusDataSource s7PlusSource)
        {
            throw new ArgumentException(
                $"Expected an {nameof(S7PlusDataSource)}, got '{source?.GetType().Name}'.",
                nameof(source)
            );
        }

        return new S7PlusDataSourceConnector(
            pool,
            s7PlusSource,
            timeProvider,
            loggerFactory.CreateLogger<S7PlusDataSourceConnector>()
        );
    }
}
