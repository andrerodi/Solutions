using System.Diagnostics.Metrics;
using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using AndRod.Solutions.Infrastructure.S7Plus.Tests.Polling;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests;

/// <summary>
/// The save-time check over a real pool and poller with an in-memory PLC. The poller runs in fake time that only the
/// test advances; the check measures with a clock that moves 400 ms on every reading, so each measured read takes
/// 400 ms.
/// </summary>
public sealed class S7PlusPollBudgetCheckTests : IAsyncLifetime
{
    private const string UNREACHABLE = "The PLC could not be reached, so the poll intervals were not checked.";

    private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Start = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeTimeProvider _clock = new(Start) { AutoAdvanceAmount = TimeSpan.FromMilliseconds(400) };
    private readonly FakeS7PlusPlc _plc;
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly S7PlusPollerPool _pool;
    private readonly S7PlusPollBudgetCheck _check;
    private int _plcsCreated;

    public S7PlusPollBudgetCheckTests()
    {
        _plc = new FakeS7PlusPlc(_time);
        _pool = new S7PlusPollerPool(
            new S7PlusMetrics(_services.GetRequiredService<IMeterFactory>()),
            _time,
            NullLoggerFactory.Instance,
            _ =>
            {
                Interlocked.Increment(ref _plcsCreated);
                return _plc;
            }
        );
        _check = new S7PlusPollBudgetCheck(_pool, _clock, NullLogger<S7PlusPollBudgetCheck>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _pool.DisposeAsync();
        await _services.DisposeAsync();

        Assert.True(_plc.MaxConcurrentCalls <= 1, $"{_plc.MaxConcurrentCalls} callers used the PLC at the same time.");
    }

    [Fact]
    public async Task BudgetCheck_IncludesOtherGroupsLeavesAndParticipants()
    {
        _plc.AddLeaf("DB.Shared", 1);
        _plc.AddLeaf("DB.Other", 2);
        _plc.AddStructure("DB.Own", ("x", 3), ("y", 4));
        // Another source polls the same PLC: 1 s, at most 1.5 s. A worst pass of 400 ms × 1.5 = 600 ms breaks it.
        S7PlusDataSource other = Source("Other", 1000, 1500, "DB.Shared", "DB.Other");
        await using var otherLease = await _pool.AcquireAsync(other.Configuration, Ct);
        TaskCompletionSource firstPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        otherLease.Session.PassCompleted += () => firstPass.TrySetResult();
        await using PollSubscription subscription = await otherLease.Session.SubscribeAsync(other, Ct);
        await firstPass.Task.WaitAsync(SafetyTimeout, Ct);
        int readsBefore = _plc.Reads.Count;

        // The changed source fits on its own (500 ms + 600 ms ≤ 2 s); an unknown path is left out.
        Result<PollBudgetCheck> checkedResult = await _check.CheckAsync(
            Source("Changed", 500, 2000, "DB.Own", "DB.Shared", "DB.Missing"),
            Ct
        );

        string[][] measured = [.. _plc.Reads.Skip(readsBefore)];
        Assert.Equal(3, measured.Length);
        Assert.All(
            measured,
            paths =>
                Assert.Equal(["DB.Other", "DB.Own.x", "DB.Own.y", "DB.Shared"], paths.Order(StringComparer.Ordinal))
        );
        Assert.Equal(ResultStatus.Invalid, checkedResult.Status);
        Assert.Equal(
            "Would break 'Other' (poll 1000 ms, max 1500 ms): reading 4 tags takes about 400 ms.",
            Assert.Single(checkedResult.ValidationErrors).ErrorMessage
        );
        Assert.Equal(1, _plcsCreated);
    }

    [Fact]
    public async Task BudgetCheck_Fits_IsCheckedWithoutWarning()
    {
        _plc.AddLeaf("DB.A", 1);

        Result<PollBudgetCheck> checkedResult = await _check.CheckAsync(Source("Changed", 500, 2000, "DB.A"), Ct);

        Assert.True(
            checkedResult.IsSuccess,
            string.Join("; ", checkedResult.ValidationErrors.Select(e => e.ErrorMessage))
        );
        Assert.Equal(new PollBudgetCheck(true, null), checkedResult.Value);
        Assert.Equal(3, _plc.Reads.Count);
        Assert.Equal(0, _pool.LeaseCount(S7PlusPlcKey.From(Source("Changed", 500, 2000).Configuration)));
    }

    [Fact]
    public async Task BudgetCheck_ChangedSourceTooTight_IsInvalid()
    {
        _plc.AddLeaf("DB.A", 1);

        Result<PollBudgetCheck> checkedResult = await _check.CheckAsync(Source("Changed", 500, 1000, "DB.A"), Ct);

        Assert.Equal(ResultStatus.Invalid, checkedResult.Status);
        Assert.Equal(
            "Reading 1 tags takes about 400 ms; with a poll interval of 500 ms the max poll interval must be at least "
                + "1100 ms.",
            Assert.Single(checkedResult.ValidationErrors).ErrorMessage
        );
    }

    [Fact]
    public async Task BudgetCheck_Unreachable_SuccessWithWarning()
    {
        _plc.ConnectFailure = new IOException("no route");

        Result<PollBudgetCheck> checkedResult = await _check.CheckAsync(Source("Changed", 500, 2000, "DB.A"), Ct);

        Assert.True(checkedResult.IsSuccess);
        Assert.Equal(new PollBudgetCheck(false, UNREACHABLE), checkedResult.Value);
    }

    [Fact]
    public async Task BudgetCheck_NoVariables_DoesNotConnect()
    {
        Result<PollBudgetCheck> checkedResult = await _check.CheckAsync(Source("Changed", 500, 2000), Ct);

        Assert.Equal(new PollBudgetCheck(true, null), checkedResult.Value);
        Assert.Equal(0, _plcsCreated);
    }

    private static S7PlusDataSource Source(string name, int pollMs, int maxMs, params string[] paths)
    {
        S7PlusDataSource source = S7PlusDataSource.Create(
            name,
            S7PlusDataSourceConfiguration.Create(
                "plc.local",
                S7PlusSecurityMode.Auto,
                "",
                Secret.Empty,
                TimeSpan.FromMilliseconds(pollMs),
                TimeSpan.FromMilliseconds(maxMs)
            )
        );

        foreach (string path in paths)
        {
            source.AddVariableEndpoint(S7PlusDataSourceVariable.Create(path));
        }

        return source;
    }
}
