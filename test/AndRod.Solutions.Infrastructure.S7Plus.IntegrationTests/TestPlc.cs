using System.Net.Sockets;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using Microsoft.Extensions.Logging.Abstractions;
using S7CommPlusDriver;

// One PLC with a limited number of sessions: the test classes must not connect in parallel.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]

namespace AndRod.Solutions.Infrastructure.S7Plus.IntegrationTests;

/// <summary>
/// The real PLC the integration tests run against: an S7-1513 (FW 2.9, TIA V17, no password). Set
/// <c>S7PLUS_TEST_HOST</c> to use another one; the tests are skipped when its port 102 cannot be reached.
/// </summary>
internal static class TestPlc
{
    public static string Host => Environment.GetEnvironmentVariable("S7PLUS_TEST_HOST") is { Length: > 0 } host
        ? host
        : "192.168.2.150";

    /// <summary>Skips the current test when the PLC does not accept a TCP connection on port 102 within 2 s.</summary>
    public static async Task SkipIfUnreachableAsync()
    {
        using TcpClient tcp = new();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken
        );
        timeout.CancelAfter(TimeSpan.FromSeconds(2));

        try
        {
            await tcp.ConnectAsync(Host, 102, timeout.Token);
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            Assert.Skip($"S7 PLC {Host}:102 is not reachable: {exception.Message}");
        }
    }

    /// <summary>A connected, read-only <see cref="DriverS7PlusPlc"/>; skips the test when the PLC is not reachable.</summary>
    public static async Task<DriverS7PlusPlc> ConnectAsync()
    {
        await SkipIfUnreachableAsync();

        DriverS7PlusPlc plc = new(
            new S7CommPlusClientOptions { Address = Host, WriteEnabled = false },
            NullLogger.Instance
        );
        await plc.ConnectAsync(TestContext.Current.CancellationToken);

        return plc;
    }
}
