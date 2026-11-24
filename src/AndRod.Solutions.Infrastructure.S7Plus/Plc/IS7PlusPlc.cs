using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.S7Plus.Values;

namespace AndRod.Solutions.Infrastructure.S7Plus.Plc;

/// <summary>
/// Read-only access to one S7-1200/1500 PLC over S7comm-Plus: the seam between the poller and the driver.
/// </summary>
/// <remarks>
/// Not thread-safe: one caller at a time. The poller serializes all access to its PLC (one read pass at a time, and
/// resolving, marker checks and browsing in between), so implementations need no locking of their own.
/// </remarks>
internal interface IS7PlusPlc : IAsyncDisposable
{
    Task ConnectAsync(CancellationToken ct);

    /// <summary>Expanded tree for a symbol path, or null if the PLC has no such symbol.</summary>
    Task<S7PlusNode?> ResolveAsync(string symbolPath, CancellationToken ct);

    /// <summary>
    /// One value per path; chunked at 1,000 per driver ReadAsync. A chunk that times out →
    /// <c>LeafValue.Bad("timeout")</c> for its paths.
    /// </summary>
    /// <exception cref="S7PlusConnectionLostException">
    /// A non-transient failure (<c>S7CommPlusException.IsTransient == false</c>, e.g. legitimation).
    /// </exception>
    Task<IReadOnlyDictionary<string, LeafValue>> ReadAsync(IReadOnlyCollection<string> leafPaths, CancellationToken ct);

    /// <summary>The PLC program's structure hash (<c>ProgramChangeMarker.StructureHash</c>); changes on a download.</summary>
    Task<string> GetProgramMarkerAsync(CancellationToken ct);

    /// <summary>Drops every resolved symbol (driver catalog, browse cache, tags), e.g. after the program changed.</summary>
    Task InvalidateSymbolsAsync(CancellationToken ct);

    /// <summary>Whether the CPU is in RUN.</summary>
    Task<bool> IsRunningAsync(CancellationToken ct);

    /// <summary>The PLC's symbol tree, at most <paramref name="maxNodes"/> nodes.</summary>
    Task<DataSourceBrowseResult> BrowseAsync(int maxNodes, CancellationToken ct);

    bool IsConnected { get; }

    /// <summary>
    /// How often the connection was established, the first connect included: it goes up on every reconnect, also one
    /// the driver did by itself between two calls. Safe to read from any thread.
    /// </summary>
    long ConnectCount { get; }
}
