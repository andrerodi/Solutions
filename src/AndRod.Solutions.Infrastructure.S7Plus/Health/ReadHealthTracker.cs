using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Infrastructure.S7Plus.Health;

/// <summary>
/// Tracks the refresh period of one source's reads and derives a health status.
/// The caller serializes <see cref="Record"/> (the poller loop is single-threaded); the state
/// readers are guarded by a lock so another thread (the health check) can read them safely.
/// </summary>
internal sealed class ReadHealthTracker(TimeSpan poll, TimeSpan max)
{
    private const int KeepPeriods = 10;
    private const int LateStreakForUnhealthy = 3;
    private const int NotLateStreakForRecovery = 3;
    private const int OnTimeStreakForHealthy = 10;

    private readonly Lock _gate = new();
    private readonly Queue<TimeSpan> _periods = new();
    private readonly Queue<ReadClass> _classes = new();
    private int _lateStreak;
    private int _notLateStreak;
    private int _onTimeStreak;
    private bool _unhealthy;
    private bool _dirty;
    private HealthStatus _status = HealthStatus.Healthy;
    private TimeSpan? _lastPassDuration;
    private int? _lastTagCount;

    public HealthStatus Status
    {
        get
        {
            lock (_gate)
                return _status;
        }
    }

    public IReadOnlyList<TimeSpan> LastRefreshPeriods
    {
        get
        {
            lock (_gate)
                return _periods.ToArray();
        }
    }

    /// <summary>How each of the kept reads was classified, oldest first; a failed read is Late.</summary>
    public IReadOnlyList<ReadClass> LastReadClasses
    {
        get
        {
            lock (_gate)
                return _classes.ToArray();
        }
    }

    public TimeSpan? LastPassDuration
    {
        get
        {
            lock (_gate)
                return _lastPassDuration;
        }
    }

    public int? LastTagCount
    {
        get
        {
            lock (_gate)
                return _lastTagCount;
        }
    }

    /// <summary>OnTime up to two thirds of the way from poll to max, Near up to max, Late beyond.</summary>
    public static ReadClass Classify(TimeSpan refresh, TimeSpan poll, TimeSpan max)
    {
        if (refresh > max)
            return ReadClass.Late;

        // refresh <= poll + (max - poll) * 2/3, in integer ticks.
        return refresh.Ticks * 3 <= poll.Ticks + max.Ticks * 2 ? ReadClass.OnTime : ReadClass.Near;
    }

    /// <param name="failed">
    /// The read did not deliver the values (it timed out or failed): a late read, whatever its period.
    /// </param>
    public void Record(TimeSpan refreshPeriod, TimeSpan passDuration, int tagCount, bool failed = false)
    {
        var c = failed ? ReadClass.Late : Classify(refreshPeriod, poll, max);
        lock (_gate)
        {
            _periods.Enqueue(refreshPeriod);
            _classes.Enqueue(c);
            while (_periods.Count > KeepPeriods)
            {
                _periods.Dequeue();
                _classes.Dequeue();
            }
            _lastPassDuration = passDuration;
            _lastTagCount = tagCount;

            _lateStreak = c == ReadClass.Late ? _lateStreak + 1 : 0;
            _notLateStreak = c != ReadClass.Late ? _notLateStreak + 1 : 0;
            _onTimeStreak = c == ReadClass.OnTime ? _onTimeStreak + 1 : 0;

            if (_lateStreak >= LateStreakForUnhealthy)
                _unhealthy = true;
            if (_unhealthy && _notLateStreak >= NotLateStreakForRecovery)
                _unhealthy = false;
            if (c != ReadClass.OnTime)
                _dirty = true;
            if (_onTimeStreak >= OnTimeStreakForHealthy)
                _dirty = false;

            _status =
                _unhealthy ? HealthStatus.Unhealthy
                : _dirty ? HealthStatus.Degraded
                : HealthStatus.Healthy;
        }
    }
}
