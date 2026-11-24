using AndRod.Solutions.Infrastructure.S7Plus.Health;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Health;

public class ReadHealthTrackerTests
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Max = TimeSpan.FromMilliseconds(1000);

    private static ReadHealthTracker New() => new(Poll, Max);

    private static void Rec(ReadHealthTracker t, int ms, int times = 1)
    {
        for (var i = 0; i < times; i++)
            t.Record(TimeSpan.FromMilliseconds(ms), TimeSpan.FromMilliseconds(50), 10);
    }

    [Theory]
    [InlineData(500, "OnTime")]
    [InlineData(833, "OnTime")]
    [InlineData(834, "Near")]
    [InlineData(1000, "Near")]
    [InlineData(1001, "Late")]
    public void Classify_Boundaries(int ms, string expected) =>
        Assert.Equal(expected, ReadHealthTracker.Classify(TimeSpan.FromMilliseconds(ms), Poll, Max).ToString());

    [Fact]
    public void FailedRead_CountsAsLateWhateverItsPeriod()
    {
        var t = New();
        t.Record(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(50), 10, failed: true);
        Assert.Equal(HealthStatus.Degraded, t.Status);
        Assert.Equal([ReadClass.Late], t.LastReadClasses);

        t.Record(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(50), 10, failed: true);
        t.Record(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(50), 10, failed: true);
        Assert.Equal(HealthStatus.Unhealthy, t.Status);
    }

    [Fact]
    public void StartsHealthy() => Assert.Equal(HealthStatus.Healthy, New().Status);

    [Fact]
    public void ThreeLateInARow_Unhealthy()
    {
        var t = New();
        Rec(t, 1500, 3);
        Assert.Equal(HealthStatus.Unhealthy, t.Status);
    }

    [Fact]
    public void TwoLate_Degraded()
    {
        var t = New();
        Rec(t, 1500, 2);
        Assert.Equal(HealthStatus.Degraded, t.Status);
    }

    [Fact]
    public void Unhealthy_ThreeNotLate_Degraded()
    {
        var t = New();
        Rec(t, 1500, 3);
        Rec(t, 500, 2);
        Assert.Equal(HealthStatus.Unhealthy, t.Status);
        Rec(t, 500);
        Assert.Equal(HealthStatus.Degraded, t.Status);
    }

    [Fact]
    public void Degraded_TenOnTime_Healthy()
    {
        var t = New();
        Rec(t, 900);
        Rec(t, 500, 9);
        Assert.Equal(HealthStatus.Degraded, t.Status);
        Rec(t, 500);
        Assert.Equal(HealthStatus.Healthy, t.Status);
    }

    [Fact]
    public void Degraded_NineOnTimeThenNear_StaysDegraded()
    {
        var t = New();
        Rec(t, 900);
        Rec(t, 500, 9);
        Rec(t, 900);
        Rec(t, 500, 9);
        Assert.Equal(HealthStatus.Degraded, t.Status);
    }

    [Fact]
    public void Near_Degraded()
    {
        var t = New();
        Rec(t, 900);
        Assert.Equal(HealthStatus.Degraded, t.Status);
    }

    [Fact]
    public void LastRefreshPeriods_KeepsTen()
    {
        var t = New();
        for (var i = 1; i <= 12; i++)
            Rec(t, i);
        Assert.Equal(10, t.LastRefreshPeriods.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(3), t.LastRefreshPeriods[0]);
        Assert.Equal(TimeSpan.FromMilliseconds(12), t.LastRefreshPeriods[^1]);
        Assert.Equal(10, t.LastTagCount);
        Assert.Equal(TimeSpan.FromMilliseconds(50), t.LastPassDuration);
    }
}
