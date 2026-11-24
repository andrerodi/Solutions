using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using AndRod.Solutions.Infrastructure.S7Plus.Values;
using Microsoft.Extensions.Logging.Abstractions;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Plc;

public class DriverS7PlusPlcTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] Paths(int count) => [.. Enumerable.Range(0, count).Select(i => $"DB.Tag{i}")];

    private static DriverS7PlusPlc CreatePlc(
        Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, LeafValue>>> readChunk
    ) => new(new S7CommPlusClientOptions { Address = "192.0.2.1" }, NullLogger.Instance, readChunk);

    private static Task<IReadOnlyDictionary<string, LeafValue>> AllOk(IReadOnlyList<string> chunk) =>
        Task.FromResult<IReadOnlyDictionary<string, LeafValue>>(
            chunk.ToDictionary(path => path, path => LeafValue.Ok(path.Length))
        );

    [Fact]
    public async Task ReadAsync_ChunkTimesOut_MarksOnlyThatChunkBad()
    {
        string[] paths = Paths(2_500);
        List<int> chunkSizes = [];
        await using DriverS7PlusPlc plc = CreatePlc(
            (chunk, _) =>
            {
                chunkSizes.Add(chunk.Count);

                return chunkSizes.Count == 2
                    ? throw new S7CommPlusTimeoutException("ReadTags", "192.0.2.1:102", 0, "timed out")
                    : AllOk(chunk);
            }
        );

        IReadOnlyDictionary<string, LeafValue> values = await plc.ReadAsync(paths, Ct);

        Assert.Equal([1_000, 1_000, 500], chunkSizes);
        Assert.Equal(2_500, values.Count);
        Assert.All(paths[..1_000], path => Assert.True(values[path].IsSuccess));
        Assert.All(paths[1_000..2_000], path => Assert.Equal(LeafValue.Bad("timeout"), values[path]));
        Assert.All(paths[2_000..], path => Assert.True(values[path].IsSuccess));
    }

    [Fact]
    public async Task ReadAsync_RequestTimeoutNotCallerToken_MarksChunkTimeout()
    {
        await using DriverS7PlusPlc plc = CreatePlc((_, _) => throw new TimeoutException());

        IReadOnlyDictionary<string, LeafValue> values = await plc.ReadAsync(Paths(3), Ct);

        Assert.All(values.Values, value => Assert.Equal(LeafValue.Bad("timeout"), value));
    }

    [Fact]
    public async Task ReadAsync_OperationCanceledWithoutCallerCancel_MarksChunkTimeout()
    {
        await using DriverS7PlusPlc plc = CreatePlc((_, _) => throw new OperationCanceledException());

        IReadOnlyDictionary<string, LeafValue> values = await plc.ReadAsync(Paths(3), Ct);

        Assert.All(values.Values, value => Assert.Equal(LeafValue.Bad("timeout"), value));
    }

    [Fact]
    public async Task ReadAsync_CallerCancels_Throws()
    {
        using CancellationTokenSource cts = new();
        await using DriverS7PlusPlc plc = CreatePlc(
            (_, _) =>
            {
                cts.Cancel();
                // The driver wraps a cancelled wait into a transient S7CommPlusException.
                throw new S7CommPlusConnectionException(
                    "ReadTags",
                    "x",
                    1,
                    true,
                    "failed",
                    new OperationCanceledException()
                );
            }
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plc.ReadAsync(Paths(3), cts.Token));
    }

    [Fact]
    public async Task ReadAsync_NonTransientFailure_ThrowsConnectionLost()
    {
        S7CommPlusLegitimationException failure = new("Legitimate", "x", 1, false, "access denied");
        await using DriverS7PlusPlc plc = CreatePlc((_, _) => throw failure);

        S7PlusConnectionLostException exception = await Assert.ThrowsAsync<S7PlusConnectionLostException>(() =>
            plc.ReadAsync(Paths(3), Ct)
        );

        Assert.Same(failure, exception.InnerException);
    }

    [Fact]
    public async Task ReadAsync_OtherTransientFailure_MarksChunkError()
    {
        await using DriverS7PlusPlc plc = CreatePlc(
            (_, _) => throw new S7CommPlusConnectionException("ReadTags", "x", 1, true, "socket reset")
        );

        IReadOnlyDictionary<string, LeafValue> values = await plc.ReadAsync(Paths(3), Ct);

        Assert.All(values.Values, value => Assert.Equal(LeafValue.Bad("error: socket reset"), value));
    }

    [Fact]
    public async Task ReadAsync_DuplicatePaths_ReadOnce()
    {
        List<string> read = [];
        await using DriverS7PlusPlc plc = CreatePlc(
            (chunk, _) =>
            {
                read.AddRange(chunk);
                return AllOk(chunk);
            }
        );

        IReadOnlyDictionary<string, LeafValue> values = await plc.ReadAsync(["DB.A", "DB.A", "DB.B"], Ct);

        Assert.Equal(["DB.A", "DB.B"], read);
        Assert.Equal(2, values.Count);
    }

    [Fact]
    public async Task ReadAsync_PathMissingFromChunkResult_IsBad()
    {
        await using DriverS7PlusPlc plc = CreatePlc(
            (chunk, _) => Task.FromResult<IReadOnlyDictionary<string, LeafValue>>(new Dictionary<string, LeafValue>())
        );

        IReadOnlyDictionary<string, LeafValue> values = await plc.ReadAsync(["DB.A"], Ct);

        Assert.False(values["DB.A"].IsSuccess);
    }

    [Fact]
    public void Constructor_WriteEnabled_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            new DriverS7PlusPlc(
                new S7CommPlusClientOptions { Address = "192.0.2.1", WriteEnabled = true },
                NullLogger.Instance
            )
        );
    }
}
