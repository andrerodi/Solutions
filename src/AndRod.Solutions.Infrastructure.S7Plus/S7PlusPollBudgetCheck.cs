using System.Net.Sockets;
using AndRod.Solutions.Application.Connections;
using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using Ardalis.Result;
using Microsoft.Extensions.Logging;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus;

/// <summary>
/// The save-time check against the PLC: reads the changed data source's leaves together with every leaf the PLC's
/// poller reads for other data sources (the worst case: all due in the same pass) three times, and evaluates the
/// median with <see cref="PollBudget"/>.
/// </summary>
/// <remarks>
/// Uses the pool's poller for the PLC (starting one if no data source polls it yet), so the measuring reads take turns
/// with the poll passes instead of competing with them on a second connection.
/// </remarks>
internal sealed class S7PlusPollBudgetCheck(
    S7PlusPollerPool pool,
    TimeProvider time,
    ILogger<S7PlusPollBudgetCheck> logger
) : IS7PlusPollBudgetCheck
{
    /// <summary>How long connecting may take before the PLC counts as unreachable.</summary>
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private const int MEASURED_READS = 3;

    private static readonly Result<PollBudgetCheck> Unreachable = new PollBudgetCheck(
        WasChecked: false,
        IS7PlusPollBudgetCheck.UNREACHABLE_WARNING
    );

    public async Task<Result<PollBudgetCheck>> CheckAsync(S7PlusDataSource changed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changed);

        string[] paths = [.. changed.S7PlusVariableEndpoints.Select(v => v.Path)];

        // Nothing of this source to read, so it adds no load.
        if (paths.Length == 0)
        {
            return PollBudgetCheck.Passed;
        }

        S7PlusDataSourceConfiguration configuration = changed.Configuration;
        SharedSessionPool<S7PlusPlcKey, S7PlusPoller>.Lease lease;

        try
        {
            lease = await AcquireAsync(configuration, ct);
        }
        catch (Exception exception) when (IsUnreachable(exception, ct))
        {
            logger.LogWarning(
                exception,
                "Could not reach PLC {Host} to check the poll intervals of data source {SourceName}.",
                configuration.Host,
                changed.Name
            );

            return Unreachable;
        }

        await using (lease)
        {
            S7PlusPoller poller = lease.Session;

            if (poller.IsConnectionDown)
            {
                return Unreachable;
            }

            Measurement measurement;

            try
            {
                // The driver's own request timeout bounds the reads.
                measurement = await poller.WithPlcAsync(
                    (plc, token) => MeasureAsync(plc, poller, changed, paths, token),
                    ct
                );
            }
            catch (Exception exception) when (IsUnreachable(exception, ct))
            {
                logger.LogWarning(
                    exception,
                    "Lost PLC {Host} while checking the poll intervals of data source {SourceName}.",
                    configuration.Host,
                    changed.Name
                );

                return Unreachable;
            }

            PollBudgetParticipant self = new(
                changed.Name,
                configuration.PollInterval,
                configuration.MaxPollInterval,
                IsChangedSource: true
            );
            Result evaluated = PollBudget.Evaluate(
                measurement.MedianRead,
                measurement.TagCount,
                [self, .. poller.Participants(changed.Id)]
            );

            return evaluated.IsSuccess ? PollBudgetCheck.Passed : Result.Invalid(evaluated.ValidationErrors);
        }
    }

    private async Task<SharedSessionPool<S7PlusPlcKey, S7PlusPoller>.Lease> AcquireAsync(
        S7PlusDataSourceConfiguration configuration,
        CancellationToken ct
    )
    {
        using CancellationTokenSource timeout = new(ConnectTimeout, time);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        return await pool.AcquireAsync(configuration, linked.Token);
    }

    private async Task<Measurement> MeasureAsync(
        IS7PlusPlc plc,
        S7PlusPoller poller,
        S7PlusDataSource changed,
        string[] paths,
        CancellationToken ct
    )
    {
        // What the poller reads for the other sources, plus this source's leaves.
        HashSet<string> leaves = new(poller.LeafPathsExcept(changed.Id), StringComparer.Ordinal);

        foreach (string path in paths)
        {
            // An unknown path is left out: the runtime health reports it.
            if (await plc.ResolveAsync(path, ct) is { } node)
            {
                leaves.UnionWith(node.LeafPaths());
            }
        }

        if (leaves.Count == 0)
        {
            return new Measurement(TimeSpan.Zero, 0);
        }

        // Resolved before measuring, as the poller does when subscribing, so the reads time only reading.
        await plc.ResolveTagsAsync(leaves, ct);

        TimeSpan[] durations = new TimeSpan[MEASURED_READS];

        for (int i = 0; i < durations.Length; i++)
        {
            long started = time.GetTimestamp();
            await plc.ReadAsync(leaves, ct);
            durations[i] = time.GetElapsedTime(started);
        }

        Array.Sort(durations);

        return new Measurement(durations[durations.Length / 2], leaves.Count);
    }

    /// <summary>Whether <paramref name="exception"/> means the PLC could not be reached (in time), not a bug.</summary>
    private static bool IsUnreachable(Exception exception, CancellationToken ct) =>
        exception switch
        {
            // The caller gave up: not the PLC's fault.
            OperationCanceledException when ct.IsCancellationRequested => false,
            OperationCanceledException or TimeoutException => true,
            S7CommPlusException or S7PlusConnectionLostException => true,
            IOException or SocketException => true,
            _ => false,
        };

    private sealed record Measurement(TimeSpan MedianRead, int TagCount);
}
