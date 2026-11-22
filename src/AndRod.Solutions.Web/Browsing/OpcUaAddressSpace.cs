using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;

namespace AndRod.Solutions.Web.Browsing;

/// <summary>An address space as browsed, with how large it is and how long the browse took.</summary>
public sealed record AddressSpaceSnapshot(DataSourceBrowseResult Result, int NodeCount, TimeSpan Duration);

/// <summary>Browses one OPC UA server and reads single nodes of it.</summary>
/// <remarks>
/// The last browse is kept, so opening the browser again does not browse a large address space again. The browse
/// connection stays open until this is disposed.
/// </remarks>
/// <param name="configuration">The server and login, or why they are invalid.</param>
/// <param name="endpointUrl">The endpoint to show, also if <paramref name="configuration"/> is invalid.</param>
public sealed class OpcUaAddressSpace(
    DataSourceConnectorProvider connectorProvider,
    Result<OpcUaDataSourceConfiguration> configuration,
    string? endpointUrl
) : IAsyncDisposable
{
    /// <summary>
    /// Serializes browsing with itself and with <see cref="DisposeAsync"/>. Not disposed: a browse still waiting for it
    /// must not fail with an <see cref="ObjectDisposedException"/>, and it holds no unmanaged resources unless its
    /// <c>AvailableWaitHandle</c> is used, which it is not.
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Cancelled by <see cref="DisposeAsync"/>, to abort a running browse. Not disposed, for the same reason as
    /// <see cref="_gate"/>; it has no timer, so there is nothing to release.
    /// </summary>
    private readonly CancellationTokenSource _disposing = new();

    /// <summary>Guarded by <see cref="_gate"/>.</summary>
    private IDataSourceConnector? _browser;

    /// <summary>The endpoint, for display.</summary>
    public string? EndpointUrl => endpointUrl;

    /// <summary>The last successful browse, or <c>null</c> if there was none yet.</summary>
    public AddressSpaceSnapshot? Last { get; private set; }

    /// <summary>The connection settings, or why they are invalid.</summary>
    public Result<OpcUaDataSourceConfiguration> GetConfiguration() => configuration;

    /// <summary>Connects if needed and browses the whole address space.</summary>
    /// <returns>The address space, or why the server could not be reached or browsed.</returns>
    public async Task<Result<AddressSpaceSnapshot>> BrowseAsync(CancellationToken cancellationToken)
    {
        Result<OpcUaDataSourceConfiguration> configuration = GetConfiguration();

        if (!configuration.IsSuccess)
        {
            return Result.Invalid(configuration.ValidationErrors);
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _disposing.Token
        );

        try
        {
            return await BrowseCoreAsync(configuration.Value, linked.Token);
        }
        catch (OperationCanceledException)
            when (_disposing.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return Result.Unavailable("The address space was closed.");
        }
    }

    private async Task<Result<AddressSpaceSnapshot>> BrowseCoreAsync(
        OpcUaDataSourceConfiguration configuration,
        CancellationToken cancellationToken
    )
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            // Checked in the gate: DisposeAsync cancels before it waits for the gate, so a connector created below
            // is always seen and disposed by it.
            cancellationToken.ThrowIfCancellationRequested();

            if (_browser is not { IsConnected: true })
            {
                if (_browser is not null)
                {
                    await _browser.DisposeAsync();
                    _browser = null;
                }

                // Browsing needs no variables; connectors to the same server share one session.
                Result<IDataSourceConnector> created = connectorProvider.Create(
                    OpcUaDataSource.Create("Web browser", configuration)
                );

                if (!created.IsSuccess)
                {
                    return Result.Error(DataPointDisplay.Describe(created));
                }

                IDataSourceConnector connector = created.Value;
                Result connected;

                try
                {
                    connected = await connector.ConnectAsync(cancellationToken);
                }
                catch
                {
                    // E.g. cancelled: the connector must not keep a session it may have acquired.
                    await connector.DisposeAsync();
                    throw;
                }

                if (!connected.IsSuccess)
                {
                    await connector.DisposeAsync();
                    return Result.Unavailable($"Could not connect: {DataPointDisplay.Describe(connected)}");
                }

                _browser = connector;
            }

            long started = Environment.TickCount64;
            IDataSourceConnector browser = _browser;
            Result<DataSourceBrowseResult> browsed = await Task.Run(
                () => browser.BrowseAsync(cancellationToken),
                cancellationToken
            );

            if (!browsed.IsSuccess)
            {
                return Result.Unavailable($"Could not browse: {DataPointDisplay.Describe(browsed)}");
            }

            Last = new AddressSpaceSnapshot(
                browsed.Value,
                CountNodes(browsed.Value.Nodes),
                TimeSpan.FromMilliseconds(Environment.TickCount64 - started)
            );

            return Last;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads the current value of one node once.</summary>
    public async Task<Result<IReadOnlyList<DataPoint>>> ReadAsync(
        DataSourceNode node,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(node);

        Result<OpcUaDataSourceConfiguration> configuration = GetConfiguration();

        if (!configuration.IsSuccess)
        {
            return Result.Invalid(configuration.ValidationErrors);
        }

        // As the application will: a data source whose only variable is the node.
        OpcUaDataSource source = OpcUaDataSource.Create("Web reader", configuration.Value);
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(node.Path, node.Name));

        Result<IDataSourceConnector> created = connectorProvider.Create(source);

        if (!created.IsSuccess)
        {
            return Result.Error(DataPointDisplay.Describe(created));
        }

        await using IDataSourceConnector reader = created.Value;
        Result connected = await reader.ConnectAsync(cancellationToken);

        return connected.IsSuccess
            ? await reader.ReadAsync(cancellationToken)
            : Result<IReadOnlyList<DataPoint>>.Unavailable([.. connected.Errors]);
    }

    private static int CountNodes(IReadOnlyList<DataSourceNode> nodes) =>
        nodes.Sum(node => 1 + CountNodes(node.Children));

    /// <summary>
    /// Aborts a running browse and closes the browse connection. Waits for the browse, so a connection it opened
    /// meanwhile is closed too instead of keeping its session open.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _disposing.CancelAsync();
        await _gate.WaitAsync();

        try
        {
            if (_browser is not null)
            {
                await _browser.DisposeAsync();
                _browser = null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
