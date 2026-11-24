using System.Diagnostics.Metrics;
using AndRod.Solutions.Infrastructure.SystemUsage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AndRod.Solutions.Infrastructure.Tests.SystemUsage;

/// <summary>The instruments of <see cref="SystemMetrics"/>, with a substitute for the machine's CPU and memory.</summary>
public sealed class SystemMetricsTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly IMeterFactory _meterFactory;
    private readonly IMachineStats _machine = Substitute.For<IMachineStats>();
    private readonly DirectoryInfo _dataDirectory = Directory.CreateTempSubdirectory("androd-system-metrics-");
    private readonly SystemUsageOptions _options = new();

    public SystemMetricsTests()
    {
        _meterFactory = _services.GetRequiredService<IMeterFactory>();
        _options.DatabasePath = Path.Combine(_dataDirectory.FullName, "app.db");
    }

    public void Dispose()
    {
        _services.Dispose();
        _dataDirectory.Delete(recursive: true);
    }

    [Fact]
    public void CpuTime_ReportsEveryModeOfTheMachine()
    {
        _machine.ReadCpuTimes().Returns(new MachineCpuTimes(User: 12, System: 4, Idle: 40, IoWait: 5, Steal: 0.7));
        CreateMetrics();

        Dictionary<string, double> byMode = Observe<double>("system.cpu.time")
            .ToDictionary(m => (string)m.Tags["cpu.mode"]!, m => m.Value);

        Assert.Equal(
            new Dictionary<string, double>
            {
                ["user"] = 12,
                ["system"] = 4,
                ["idle"] = 40,
                ["iowait"] = 5,
                ["steal"] = 0.7,
            },
            byMode
        );
    }

    [Fact]
    public void Memory_ReportsUsedAndFreeAndTheLimitOfTheMachine()
    {
        _machine.ReadMemory().Returns(new MachineMemory(TotalBytes: 1000, AvailableBytes: 300));
        CreateMetrics();

        Dictionary<string, long> byState = Observe<long>("system.memory.usage")
            .ToDictionary(m => (string)m.Tags["system.memory.state"]!, m => m.Value);
        long limit = Assert.Single(Observe<long>("system.memory.limit")).Value;

        Assert.Equal(new Dictionary<string, long> { ["used"] = 700, ["free"] = 300 }, byState);
        Assert.Equal(1000, limit);
    }

    [Fact]
    public void MachineInstruments_WhenTheMachineCannotBeRead_ReportNothing()
    {
        _machine.ReadCpuTimes().Returns((MachineCpuTimes?)null);
        _machine.ReadMemory().Returns((MachineMemory?)null);
        CreateMetrics();

        Assert.Empty(Observe<double>("system.cpu.time"));
        Assert.Empty(Observe<long>("system.memory.usage"));
        Assert.Empty(Observe<long>("system.memory.limit"));
    }

    [Fact]
    public void DatabaseSize_IncludesTheWriteAheadLog()
    {
        File.WriteAllBytes(_options.DatabasePath!, new byte[4096]);
        File.WriteAllBytes(_options.DatabasePath + "-wal", new byte[1000]);
        File.WriteAllBytes(_options.DatabasePath + "-shm", new byte[200]);
        CreateMetrics();

        Assert.Equal(5296, Assert.Single(Observe<long>("androd.database.size")).Value);
    }

    [Fact]
    public void DatabaseSize_WithoutADatabasePath_ReportsNothing()
    {
        _options.DatabasePath = null;
        CreateMetrics();

        Assert.Empty(Observe<long>("androd.database.size"));
    }

    [Fact]
    public void FilesystemUsage_ReportsTheVolumeOfTheDatabase()
    {
        CreateMetrics();
        DriveInfo drive = new(_dataDirectory.FullName);

        List<CollectedMeasurement<long>> usage = Observe<long>("system.filesystem.usage");
        long limit = Assert.Single(Observe<long>("system.filesystem.limit")).Value;

        long free = Assert.Single(usage, m => (string)m.Tags["system.filesystem.state"]! == "free").Value;
        long used = Assert.Single(usage, m => (string)m.Tags["system.filesystem.state"]! == "used").Value;
        Assert.Equal(drive.TotalSize, limit);
        Assert.Equal(limit, free + used);
        Assert.True(free > 0);
    }

    [Fact]
    public void ProcessInstruments_ReportThisProcess()
    {
        CreateMetrics();

        Assert.True(Assert.Single(Observe<double>("process.uptime")).Value > 0);
        Assert.True(Assert.Single(Observe<long>("androd.process.handles")).Value > 0);
    }

    [Fact]
    public void RecordDispatchDelay_RecordsSeconds()
    {
        SystemMetrics metrics = CreateMetrics();
        using MetricCollector<double> delay = Collect<double>("androd.thread_pool.dispatch_delay");

        metrics.RecordDispatchDelay(TimeSpan.FromMilliseconds(250));

        Assert.Equal(0.25, Assert.Single(delay.GetMeasurementSnapshot()).Value);
    }

    private SystemMetrics CreateMetrics() => new(_meterFactory, _machine, Options.Create(_options));

    private MetricCollector<T> Collect<T>(string instrumentName)
        where T : struct => new(_meterFactory, SystemMetrics.METER_NAME, instrumentName);

    private List<CollectedMeasurement<T>> Observe<T>(string instrumentName)
        where T : struct
    {
        using MetricCollector<T> collector = Collect<T>(instrumentName);
        collector.RecordObservableInstruments();
        return [.. collector.GetMeasurementSnapshot()];
    }
}
