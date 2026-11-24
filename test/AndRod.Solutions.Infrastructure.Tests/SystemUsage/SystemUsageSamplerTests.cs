using System.Diagnostics.Metrics;
using AndRod.Solutions.Infrastructure.SystemUsage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace AndRod.Solutions.Infrastructure.Tests.SystemUsage;

/// <summary>
/// <see cref="SystemUsageSampler"/> over the real <c>System.Runtime</c> meter and a <see cref="SystemMetrics"/> with a
/// substitute machine.
/// </summary>
public sealed class SystemUsageSamplerTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly IMachineStats _machine = Substitute.For<IMachineStats>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.Zero));
    private readonly DirectoryInfo _dataDirectory = Directory.CreateTempSubdirectory("androd-sampler-");
    private readonly SystemUsageOptions _options = new()
    {
        SampleInterval = TimeSpan.FromSeconds(5),
        History = TimeSpan.FromSeconds(15),
    };
    private readonly SystemMetrics _metrics;
    private readonly SystemUsageSampler _sampler;

    public SystemUsageSamplerTests()
    {
        _options.DatabasePath = Path.Combine(_dataDirectory.FullName, "app.db");
        File.WriteAllBytes(_options.DatabasePath, new byte[4096]);
        _machine.ReadCpuTimes().Returns(new MachineCpuTimes(User: 12, System: 4, Idle: 40, IoWait: 5, Steal: 0.7));
        _machine.ReadMemory().Returns(new MachineMemory(TotalBytes: 1000, AvailableBytes: 300));

        IOptions<SystemUsageOptions> options = Options.Create(_options);
        _metrics = new SystemMetrics(_services.GetRequiredService<IMeterFactory>(), _machine, options);
        _sampler = new SystemUsageSampler(_metrics, options, _time);
    }

    public void Dispose()
    {
        _sampler.Dispose();
        _services.Dispose();
        _dataDirectory.Delete(recursive: true);
    }

    [Fact]
    public void TakeSample_ReadsTheRuntimeInstruments()
    {
        SystemUsageSample sample = _sampler.TakeSample();

        Assert.Equal(_time.GetUtcNow(), sample.Timestamp);
        Assert.True(sample.ProcessCpuSeconds > 0);
        Assert.Equal(Environment.ProcessorCount, sample.CpuCount);
        Assert.True(sample.WorkingSetBytes > 0);
        Assert.True(sample.GcHeapBytes > 0);
        Assert.True(sample.ThreadPoolThreads > 0);
        Assert.NotNull(sample.GcPauseSeconds);
        Assert.NotNull(sample.Gen2Collections);
        Assert.NotNull(sample.ThreadPoolQueueLength);
    }

    [Fact]
    public void TakeSample_ReadsTheSystemMetrics()
    {
        SystemUsageSample sample = _sampler.TakeSample();

        Assert.Equal(16.7, sample.MachineCpuBusySeconds!.Value, precision: 10);
        Assert.Equal(61.7, sample.MachineCpuTotalSeconds!.Value, precision: 10);
        Assert.Equal(700, sample.MachineMemoryUsedBytes);
        Assert.Equal(1000, sample.MachineMemoryTotalBytes);
        Assert.Equal(4096, sample.DatabaseBytes);
        Assert.True(sample.DiskFreeBytes > 0);
        Assert.True(sample.DiskTotalBytes >= sample.DiskFreeBytes);
        Assert.True(sample.Handles > 0);
        Assert.True(sample.UptimeSeconds > 0);
    }

    [Fact]
    public void TakeSample_IgnoresOtherSystemMetricsInstances()
    {
        using ServiceProvider otherServices = new ServiceCollection().AddMetrics().BuildServiceProvider();
        _ = new SystemMetrics(
            otherServices.GetRequiredService<IMeterFactory>(),
            _machine,
            Options.Create(new SystemUsageOptions())
        );

        Assert.Equal(1000, _sampler.TakeSample().MachineMemoryTotalBytes);
    }

    [Fact]
    public void TakeSample_WhenTheMachineCannotBeRead_LeavesItsValuesEmpty()
    {
        _machine.ReadCpuTimes().Returns((MachineCpuTimes?)null);
        _machine.ReadMemory().Returns((MachineMemory?)null);

        SystemUsageSample sample = _sampler.TakeSample();

        Assert.Null(sample.MachineCpuBusySeconds);
        Assert.Null(sample.MachineCpuTotalSeconds);
        Assert.Null(sample.MachineMemoryUsedBytes);
        Assert.Null(sample.MachineMemoryTotalBytes);
    }

    [Fact]
    public void TakeSample_ReportsTheLongestDispatchDelaySinceThePreviousSample()
    {
        _metrics.RecordDispatchDelay(TimeSpan.FromMilliseconds(5));
        _metrics.RecordDispatchDelay(TimeSpan.FromMilliseconds(80));
        _metrics.RecordDispatchDelay(TimeSpan.FromMilliseconds(20));

        SystemUsageSample first = _sampler.TakeSample();
        SystemUsageSample second = _sampler.TakeSample();

        Assert.Equal(0.08, first.MaxDispatchDelaySeconds);
        Assert.Null(second.MaxDispatchDelaySeconds);
    }

    [Fact]
    public void TakeSample_CountsTheExceptionsThrown()
    {
        long before = _sampler.TakeSample().ExceptionCount;

        for (int i = 0; i < 3; i++)
        {
            try
            {
                throw new InvalidOperationException("Counted.");
            }
            catch (InvalidOperationException)
            {
                // Only thrown to be counted.
            }
        }

        // Other tests may throw at the same time.
        Assert.True(_sampler.TakeSample().ExceptionCount >= before + 3);
    }

    [Fact]
    public void Samples_KeepOnlyTheHistory_OldestFirst()
    {
        List<SystemUsageSample> taken = [];

        for (int i = 0; i < 5; i++)
        {
            taken.Add(_sampler.TakeSample());
            _time.Advance(_options.SampleInterval);
        }

        // 15 s of history at 5 s per sample.
        Assert.Equal(taken[2..], _sampler.Samples);
    }

    [Fact]
    public void TakeSample_RaisesSampled()
    {
        int raised = 0;
        _sampler.Sampled += () => raised++;

        _sampler.TakeSample();

        Assert.Equal(1, raised);
    }
}
