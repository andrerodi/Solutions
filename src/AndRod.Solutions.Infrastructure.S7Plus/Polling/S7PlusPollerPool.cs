using AndRod.Solutions.Application.Connections;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using Microsoft.Extensions.Logging;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Polling;

/// <summary>
/// Shares one <see cref="S7PlusPoller"/>, and so one PLC connection, between all data sources of the same PLC and login
/// (see <see cref="S7PlusPlcKey"/>). The poller is started by the first data source and disposed when the last one
/// releases it.
/// </summary>
/// <remarks>
/// Registered as a singleton. A poller that broke (e.g. the login was rejected) is not handed out again: the next acquire
/// starts a new one, and the broken one is disposed once its last data source moved on.
/// </remarks>
internal sealed class S7PlusPollerPool : IAsyncDisposable
{
    private readonly S7PlusMetrics _metrics;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<S7PlusPollerPool> _logger;
    private readonly Func<S7PlusPlcKey, IS7PlusPlc> _createPlc;
    private readonly SharedSessionPool<S7PlusPlcKey, S7PlusPoller> _pollers;

    public S7PlusPollerPool(S7PlusMetrics metrics, TimeProvider time, ILoggerFactory loggerFactory)
        : this(metrics, time, loggerFactory, createPlc: null) { }

    /// <param name="createPlc">Replaces the driver-backed PLC; for tests.</param>
    internal S7PlusPollerPool(
        S7PlusMetrics metrics,
        TimeProvider time,
        ILoggerFactory loggerFactory,
        Func<S7PlusPlcKey, IS7PlusPlc>? createPlc
    )
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _metrics = metrics;
        _time = time;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<S7PlusPollerPool>();
        _createPlc = createPlc ?? CreateDriverPlc;
        _pollers = new SharedSessionPool<S7PlusPlcKey, S7PlusPoller>(
            poller => poller.DisposeAsync(),
            _logger,
            isOutdated: poller => poller.IsBroken
        );
    }

    /// <summary>The number of leases held on the poller of <paramref name="key"/>.</summary>
    public int LeaseCount(S7PlusPlcKey key) => _pollers.LeaseCount(key);

    /// <summary>
    /// A lease on the started poller of the PLC of <paramref name="configuration"/>, starting one only if no data source
    /// uses that PLC and login yet. Dispose the lease to release it.
    /// </summary>
    /// <remarks>Rethrows the failure to connect, e.g. an unreachable PLC or a rejected login.</remarks>
    public Task<SharedSessionPool<S7PlusPlcKey, S7PlusPoller>.Lease> AcquireAsync(
        S7PlusDataSourceConfiguration configuration,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(configuration);

        S7PlusPlcKey key = S7PlusPlcKey.From(configuration);

        return _pollers.AcquireAsync(key, token => StartAsync(key, token), ct);
    }

    public ValueTask DisposeAsync() => _pollers.DisposeAsync();

    private async Task<S7PlusPoller> StartAsync(S7PlusPlcKey key, CancellationToken ct)
    {
        // The key's ToString leaves the password out.
        _logger.LogInformation("Connecting to S7 PLC {Plc}.", key);

        S7PlusPoller poller = new(_createPlc(key), _time, _metrics, _loggerFactory.CreateLogger<S7PlusPoller>())
        {
            Host = key.Host,
        };

        try
        {
            await poller.StartAsync(ct);
        }
        catch
        {
            // Disposes the PLC too.
            await poller.DisposeAsync();
            throw;
        }

        _logger.LogInformation("Connected to S7 PLC {Plc}.", key);

        return poller;
    }

    private IS7PlusPlc CreateDriverPlc(S7PlusPlcKey key) =>
        new DriverS7PlusPlc(
            new S7CommPlusClientOptions
            {
                Address = key.Host,
                SecurityMode = ToDriver(key.SecurityMode),
                Username = key.UserName,
                Password = key.Password,
                WriteEnabled = false,
            },
            _loggerFactory.CreateLogger<DriverS7PlusPlc>()
        );

    private static S7CommPlusSecurityMode ToDriver(S7PlusSecurityMode mode) =>
        mode switch
        {
            S7PlusSecurityMode.Tls => S7CommPlusSecurityMode.Tls,
            S7PlusSecurityMode.LegacyChallenge => S7CommPlusSecurityMode.LegacyChallenge,
            _ => S7CommPlusSecurityMode.Auto,
        };
}
