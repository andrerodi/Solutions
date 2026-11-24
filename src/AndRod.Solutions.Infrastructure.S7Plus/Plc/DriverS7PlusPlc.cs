using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.S7Plus.Values;
using Microsoft.Extensions.Logging;
using S7CommPlusDriver;
using S7CommPlusDriver.ClientApi;

namespace AndRod.Solutions.Infrastructure.S7Plus.Plc;

/// <summary><see cref="IS7PlusPlc"/> over one <see cref="S7CommPlusClient"/> of the S7CommPlusDriver library.</summary>
/// <remarks>
/// <para>
/// Not thread-safe, like the interface: one caller at a time (the poller). The client stays read-only
/// (<see cref="S7CommPlusClientOptions.WriteEnabled"/> must be false) and reconnects by itself after transient failures.
/// </para>
/// <para>
/// Values are <see cref="PlcTag.GetValue"/> as-is: on the test PLC (S7-1513, FW 2.9) every type comes back as a plain
/// .NET value (bool, byte, short, ushort, int, uint, float, string, DateTime; Time as int milliseconds), and a DTL is a
/// structure whose members are leaves, so no conversion is needed.
/// </para>
/// </remarks>
internal sealed class DriverS7PlusPlc : IS7PlusPlc
{
    /// <summary>
    /// Tags per driver <c>ReadAsync</c>. One call runs under one request timeout (5 s) however many tags it reads; on an
    /// S7-1513 a tag takes 0.1-0.4 ms, so 1,000 stay far below it.
    /// </summary>
    internal const int READ_CHUNK_SIZE = 1_000;

    /// <summary>
    /// How long resolving tags may take: the driver browses the whole symbol catalog once, which for a large program
    /// takes far longer than the 5 s request timeout (its README suggests 2 minutes).
    /// </summary>
    internal static readonly TimeSpan TagResolveTimeout = TimeSpan.FromMinutes(2);

    private readonly S7CommPlusClient _client;
    private readonly S7CommPlusSymbolBrowser _browser;
    private readonly ILogger _logger;
    private readonly Func<
        IReadOnlyList<string>,
        CancellationToken,
        Task<IReadOnlyDictionary<string, LeafValue>>
    > _readChunk;

    /// <summary>Resolved tags by symbol path, reused every read until <see cref="InvalidateSymbolsAsync"/>.</summary>
    private readonly Dictionary<string, PlcTag> _tags = new(StringComparer.Ordinal);

    /// <summary>Paths the PLC has no symbol for, so they are not looked up on every read.</summary>
    private readonly HashSet<string> _unknown = new(StringComparer.Ordinal);

    /// <summary>Browsed children by symbol path ("" for the data blocks).</summary>
    private readonly Dictionary<string, IReadOnlyList<S7CommPlusBrowseNode>> _children = new(StringComparer.Ordinal);

    private long _connects;

    public DriverS7PlusPlc(S7CommPlusClientOptions options, ILogger logger)
        : this(options, logger, readChunk: null) { }

    /// <param name="readChunk">Replaces reading one chunk from the PLC; for tests of the chunk error handling.</param>
    internal DriverS7PlusPlc(
        S7CommPlusClientOptions options,
        ILogger logger,
        Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, LeafValue>>>? readChunk
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        if (options.WriteEnabled)
        {
            throw new ArgumentException(
                "The S7comm-Plus connector is read-only; WriteEnabled must be false.",
                nameof(options)
            );
        }

        _client = new S7CommPlusClient(options);
        _client.ConnectionStateChanged += OnConnectionStateChanged;
        _browser = new S7CommPlusSymbolBrowser(_client);
        _logger = logger;
        _readChunk = readChunk ?? ReadChunkFromPlcAsync;
    }

    public bool IsConnected => _client.IsConnected;

    public long ConnectCount => Interlocked.Read(ref _connects);

    public Task ConnectAsync(CancellationToken ct) => _client.ConnectAsync(ct);

    public async Task<S7PlusNode?> ResolveAsync(string symbolPath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbolPath);

        S7CommPlusBrowseNode? node = await FindNodeAsync(symbolPath, ct);

        return node is null ? null : await ExpandAsync(node, ct);
    }

    /// <remarks>
    /// One catalog lookup (<c>GetTagsBySymbolsAsync</c>) for all paths not resolved yet, under
    /// <see cref="TagResolveTimeout"/> rather than the request timeout; the driver keeps the catalog until it is
    /// invalidated. A non-transient failure is thrown as <see cref="S7PlusConnectionLostException"/>.
    /// </remarks>
    public async Task<IReadOnlySet<string>> ResolveTagsAsync(
        IReadOnlyCollection<string> leafPaths,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(leafPaths);

        string[] unresolved =
        [
            .. leafPaths
                .Where(path => !_tags.ContainsKey(path) && !_unknown.Contains(path))
                .Distinct(StringComparer.Ordinal),
        ];

        if (unresolved.Length > 0)
        {
            IReadOnlyDictionary<string, PlcTag> resolved;

            try
            {
                resolved = await _client.ExecuteWithTimeoutAsync(
                    TagResolveTimeout,
                    token => _client.GetTagsBySymbolsAsync(unresolved, token),
                    ct
                );
            }
            catch (S7CommPlusException exception) when (!exception.IsTransient && !ct.IsCancellationRequested)
            {
                throw new S7PlusConnectionLostException(
                    $"S7 PLC connection failed and cannot recover by itself: {exception.Message}",
                    exception
                );
            }

            foreach (string path in unresolved)
            {
                if (resolved.TryGetValue(path, out PlcTag? tag))
                {
                    _tags[path] = tag;
                }
                else
                {
                    _unknown.Add(path);
                }
            }
        }

        return leafPaths.Where(_unknown.Contains).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, LeafValue>> ReadAsync(
        IReadOnlyCollection<string> leafPaths,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(leafPaths);

        string[] paths = [.. leafPaths.Distinct(StringComparer.Ordinal)];
        Dictionary<string, LeafValue> values = new(paths.Length, StringComparer.Ordinal);

        foreach (string[] chunk in paths.Chunk(READ_CHUNK_SIZE))
        {
            IReadOnlyDictionary<string, LeafValue> read = await ReadChunkAsync(chunk, ct);

            foreach (string path in chunk)
            {
                values[path] = read.TryGetValue(path, out LeafValue? value) ? value : LeafValue.Bad("not read");
            }
        }

        return values;
    }

    public async Task<string> GetProgramMarkerAsync(CancellationToken ct)
    {
        S7CommPlusPlcStructureSnapshot structure = await _client.GetPlcStructureXmlAsync(ct);

        return structure.ProgramChangeMarker.StructureHash;
    }

    public async Task InvalidateSymbolsAsync(CancellationToken ct)
    {
        await _client.InvalidateSymbolCatalogAsync(ct);
        _browser.ClearCache();
        _children.Clear();
        _tags.Clear();
        _unknown.Clear();
    }

    public async Task<bool> IsRunningAsync(CancellationToken ct)
    {
        S7CommPlusCpuState state = await _client.GetCpuStateAsync(ct);

        return state.OperatingState == S7CommPlusCpuOperatingState.Run;
    }

    /// <remarks>
    /// Walks the symbol browser like <see cref="ResolveAsync"/> does and through the same cache, so every path it
    /// returns resolves. On the test S7-1513 the whole tree (51,000 nodes) takes about 3 s.
    /// </remarks>
    public Task<DataSourceBrowseResult> BrowseAsync(int maxNodes, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxNodes);

        return S7PlusSymbolTree.BuildAsync(ChildrenAsync, maxNodes, ct);
    }

    public ValueTask DisposeAsync()
    {
        _client.ConnectionStateChanged -= OnConnectionStateChanged;

        return _client.DisposeAsync();
    }

    /// <summary>Raised by the driver on its own threads, also for the reconnects it does by itself.</summary>
    private void OnConnectionStateChanged(object? sender, S7CommPlusConnectionStateChangedEventArgs e)
    {
        if (e.NewState == S7CommPlusConnectionState.Connected)
        {
            Interlocked.Increment(ref _connects);
        }
    }

    /// <summary>
    /// Reads one chunk, turning a timeout or other transient failure into Bad values for the whole chunk; throws for a
    /// non-transient failure and for cancellation by <paramref name="ct"/>.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, LeafValue>> ReadChunkAsync(string[] chunk, CancellationToken ct)
    {
        string? failure;

        try
        {
            return await _readChunk(chunk, ct);
        }
        // The driver wraps a cancelled wait in a transient S7CommPlusException: the caller's cancellation comes first.
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (Exception exception)
            when (exception is S7CommPlusTimeoutException or TimeoutException or OperationCanceledException)
        {
            // Not the caller's token: the request timeout. A late read, not a lost connection.
            _logger.LogWarning(
                "Reading {Count} S7 tags timed out; they are Bad for this read: {Message}",
                chunk.Length,
                exception.Message
            );
            failure = "timeout";
        }
        catch (S7CommPlusException exception) when (!exception.IsTransient)
        {
            throw new S7PlusConnectionLostException(
                $"S7 PLC connection failed and cannot recover by itself: {exception.Message}",
                exception
            );
        }
        catch (S7CommPlusException exception)
        {
            _logger.LogWarning(exception, "Reading {Count} S7 tags failed; they are Bad for this read.", chunk.Length);
            failure = "error: " + exception.Message;
        }

        LeafValue bad = LeafValue.Bad(failure);

        return chunk.ToDictionary(path => path, _ => bad, StringComparer.Ordinal);
    }

    /// <summary>Reads the chunk's resolved tags in one driver request; the others are unknown.</summary>
    private async Task<IReadOnlyDictionary<string, LeafValue>> ReadChunkFromPlcAsync(
        IReadOnlyList<string> chunk,
        CancellationToken ct
    )
    {
        Dictionary<string, LeafValue> values = new(chunk.Count, StringComparer.Ordinal);
        List<string> known = new(chunk.Count);

        foreach (string path in chunk)
        {
            if (_tags.ContainsKey(path))
            {
                known.Add(path);
            }
            else
            {
                values[path] = LeafValue.Bad("unknown symbol");
            }
        }

        if (known.Count == 0)
        {
            return values;
        }

        S7CommPlusBatchResult<S7CommPlusTagReadResult> result = await _client.ReadAsync(
            known.Select(path => _tags[path]).ToList(),
            ct
        );

        // The items come back in request order, one per tag.
        for (int i = 0; i < known.Count; i++)
        {
            values[known[i]] =
                i >= result.Items.Count ? LeafValue.Bad("not read")
                : result.Items[i].IsSuccess ? LeafValue.Ok(result.Items[i].Tag.GetValue())
                : LeafValue.Bad($"0x{result.Items[i].ItemError:X}");
        }

        return values;
    }

    /// <summary>The node at <paramref name="path"/>, found by browsing down from the data blocks; null if none.</summary>
    private async Task<S7CommPlusBrowseNode?> FindNodeAsync(string path, CancellationToken ct)
    {
        S7CommPlusBrowseNode? parent = null;

        while (true)
        {
            S7CommPlusBrowseNode? next = null;

            foreach (S7CommPlusBrowseNode node in await ChildrenAsync(parent, ct))
            {
                if (node.SymbolPath == path)
                {
                    return node;
                }

                if (
                    node.HasChildren
                    && (
                        path.StartsWith(node.SymbolPath + ".", StringComparison.Ordinal)
                        || path.StartsWith(node.SymbolPath + "[", StringComparison.Ordinal)
                    )
                )
                {
                    next = node;
                    break;
                }
            }

            if (next is null)
            {
                return null;
            }

            parent = next;
        }
    }

    /// <summary>The node with everything below it, down to the leaves.</summary>
    private async Task<S7PlusNode> ExpandAsync(S7CommPlusBrowseNode node, CancellationToken ct)
    {
        if (S7PlusSymbolTree.IsLeaf(node))
        {
            return new S7PlusNode(node.Name, node.SymbolPath, S7PlusNodeKind.Leaf, []);
        }

        if (!node.HasChildren)
        {
            // E.g. an empty structure.
            return new S7PlusNode(node.Name, node.SymbolPath, S7PlusNodeKind.Structure, []);
        }

        IReadOnlyList<S7CommPlusBrowseNode> members = await ChildrenAsync(node, ct);
        List<S7PlusNode> children = new(members.Count);

        foreach (S7CommPlusBrowseNode member in members)
        {
            children.Add(await ExpandAsync(member, ct));
        }

        // The driver names the elements of an array after it: Steps[0], Steps[1], ...
        bool isArrayOfStructures =
            node.IsArray && members.All(member => member.Name.StartsWith(node.Name + "[", StringComparison.Ordinal));

        return new S7PlusNode(
            node.Name,
            node.SymbolPath,
            isArrayOfStructures ? S7PlusNodeKind.ArrayOfStructures : S7PlusNodeKind.Structure,
            children
        );
    }

    /// <summary>The children of a node (the data blocks for null), browsed once until invalidated.</summary>
    private async Task<IReadOnlyList<S7CommPlusBrowseNode>> ChildrenAsync(
        S7CommPlusBrowseNode? node,
        CancellationToken ct
    )
    {
        string key = node?.SymbolPath ?? string.Empty;

        if (!_children.TryGetValue(key, out IReadOnlyList<S7CommPlusBrowseNode>? children))
        {
            children = await _browser.BrowseNodeAsync(node?.SymbolPath!, ct);
            _children[key] = children;
        }

        return children;
    }
}
