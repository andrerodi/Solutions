using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Application.DataTargets;

/// <summary>
/// A live connection to one <see cref="DataTarget"/> that publishes <see cref="DataPoint"/>s to it.
/// Implemented once per protocol (e.g. MQTT) and created by an <see cref="IDataTargetPublisherFactory"/>.
/// </summary>
public interface IDataTargetPublisher : IAsyncDisposable
{
    /// <summary>The data target this publisher writes to.</summary>
    DataTargetId TargetId { get; }

    /// <summary>Whether <see cref="ConnectAsync"/> succeeded and the connection has not been closed since.</summary>
    bool IsConnected { get; }

    /// <summary>
    /// Opens the connection to the target.
    /// </summary>
    /// <returns><see cref="ResultStatus.Unavailable"/> if the target cannot be reached or rejects the login.</returns>
    Task<Result> ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes the given data points.
    /// </summary>
    /// <returns><see cref="ResultStatus.Unavailable"/> if not connected or the target rejects a message.</returns>
    Task<Result> PublishAsync(
        IReadOnlyCollection<DataPoint> dataPoints,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Checks whether the target is available and working, by asking it over the open connection rather than
    /// trusting <see cref="IsConnected"/>, which may lag behind a connection that was just lost.
    /// </summary>
    /// <returns>
    /// <see cref="HealthStatus.Healthy"/> if the target answers and works normally, <see cref="HealthStatus.Degraded"/>
    /// if it answers but reports a problem, and <see cref="HealthStatus.Unhealthy"/> if not connected or the
    /// target does not answer. Never throws for an unavailable target.
    /// </returns>
    Task<HealthCheckResult> CheckHealthAsync(CancellationToken cancellationToken = default);

    /// <summary>Closes the connection. Does nothing if not connected.</summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
