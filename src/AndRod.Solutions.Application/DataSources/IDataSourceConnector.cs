using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Application.DataSources;

/// <summary>
/// A live connection to one <see cref="DataSource"/> that reads the values of its variables.
/// Implemented once per protocol (e.g. OPC UA) and created by an <see cref="IDataSourceConnectorFactory"/>.
/// </summary>
public interface IDataSourceConnector : IAsyncDisposable
{
    /// <summary>The data source this connector reads from.</summary>
    DataSourceId SourceId { get; }

    /// <summary>Whether <see cref="ConnectAsync"/> succeeded and the connection has not been closed since.</summary>
    bool IsConnected { get; }

    /// <summary>
    /// Opens the connection to the source.
    /// </summary>
    /// <returns><see cref="ResultStatus.Unavailable"/> if the source cannot be reached or rejects the login.</returns>
    Task<Result> ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the current value of every variable of the source once.
    /// </summary>
    /// <returns>One <see cref="DataPoint"/> per variable, or <see cref="ResultStatus.Unavailable"/> if not connected.</returns>
    Task<Result<IReadOnlyList<DataPoint>>> ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams a <see cref="DataPoint"/> whenever a variable of the source changes, until
    /// <paramref name="cancellationToken"/> is cancelled or the connection is closed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connector is not connected.</exception>
    IAsyncEnumerable<DataPoint> SubscribeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the whole address space of the source as a tree, so a user can select the nodes to read, including
    /// structures and the members of a structure the source exposes as nodes of their own.
    /// </summary>
    /// <returns>
    /// The tree, or <see cref="ResultStatus.Unavailable"/> if not connected or the source cannot be browsed.
    /// </returns>
    Task<Result<DataSourceBrowseResult>> BrowseAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether the source is available and working, by asking it over the open connection rather than
    /// trusting <see cref="IsConnected"/>, which may lag behind a connection that was just lost.
    /// </summary>
    /// <returns>
    /// <see cref="HealthStatus.Healthy"/> if the source answers and works normally, <see cref="HealthStatus.Degraded"/>
    /// if it answers but reports a problem (e.g. it is shutting down), and <see cref="HealthStatus.Unhealthy"/> if
    /// not connected or the source does not answer. Never throws for an unavailable source.
    /// </returns>
    Task<HealthCheckResult> CheckHealthAsync(CancellationToken cancellationToken = default);

    /// <summary>Closes the connection. Does nothing if not connected.</summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
