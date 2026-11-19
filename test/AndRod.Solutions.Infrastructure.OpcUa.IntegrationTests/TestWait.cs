namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>Waiting for something the client or the server does in the background.</summary>
internal static class TestWait
{
    /// <summary>How long a test waits before it fails.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Cancelled after <see cref="Timeout"/>, or earlier when the test run is cancelled.</summary>
    public static CancellationTokenSource CreateTimeout()
    {
        CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken
        );
        timeout.CancelAfter(Timeout);

        return timeout;
    }

    /// <summary>Whether <paramref name="timeout"/> fired because the time ran out, not because the run was cancelled.</summary>
    public static bool TimedOut(CancellationTokenSource timeout)
    {
        return timeout.IsCancellationRequested && !TestContext.Current.CancellationToken.IsCancellationRequested;
    }

    /// <summary>Polls <paramref name="condition"/> until it holds, failing after <see cref="Timeout"/>.</summary>
    public static async Task UntilAsync(Func<bool> condition, string description)
    {
        using CancellationTokenSource timeout = CreateTimeout();

        try
        {
            while (!condition())
            {
                await Task.Delay(50, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (TimedOut(timeout))
        {
            Assert.Fail($"Timed out after {Timeout.TotalSeconds:0}s waiting until {description}.");
        }
    }
}
