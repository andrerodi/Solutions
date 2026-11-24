using Microsoft.Extensions.Time.Testing;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Polling;

/// <summary>
/// A <see cref="FakeTimeProvider"/> whose wall clock can be stepped (by <see cref="Offset"/>, also backwards) while its
/// monotonic timestamp and timers go on unchanged, like a system clock adjusted by NTP or by hand.
/// </summary>
internal sealed class SteppedTimeProvider(FakeTimeProvider inner) : TimeProvider
{
    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => inner.GetUtcNow() + Offset;

    public override long GetTimestamp() => inner.GetTimestamp();

    public override long TimestampFrequency => inner.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        inner.CreateTimer(callback, state, dueTime, period);
}
