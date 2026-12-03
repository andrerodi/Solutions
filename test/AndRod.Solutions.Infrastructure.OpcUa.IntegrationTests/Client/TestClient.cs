using System.Diagnostics.Metrics;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.DependencyInjection;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;

/// <summary>
/// The OPC UA infrastructure as the application registers it (<see cref="DI.AddOpcUaInfrastructure"/>), with the
/// log messages of the client captured for assertions.
/// </summary>
internal sealed class TestClient : IAsyncDisposable
{
    private static readonly string ClientPkiRoot = Path.Combine(TestPki.Root, "client");

    private readonly ServiceProvider _services;

    /// <param name="reconnectPolicy">Replaces the reconnect policy of the sessions, e.g. to give up sooner.</param>
    /// <param name="loginRetryDelay">Replaces <see cref="OpcUaConnectorOptions.LoginRetryDelay"/>.</param>
    public TestClient(Func<IReconnectPolicy>? reconnectPolicy = null, TimeSpan? loginRetryDelay = null)
    {
        ServiceCollection services = new();

        if (reconnectPolicy is not null)
        {
            // Registered first: AddOpcUaInfrastructure only adds the client if none is registered yet.
            services.AddSingleton(sp => new OpcUaClient(
                sp.GetRequiredService<IManagedSessionFactory>(),
                sp.GetRequiredService<OpcUaMetrics>(),
                sp.GetRequiredService<IOptions<OpcUaConnectorOptions>>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<OpcUaClient>>(),
                reconnectPolicy
            ));
        }

        _services = services
            .AddLogging(logging => logging.AddProvider(Logs).SetMinimumLevel(LogLevel.Debug))
            .AddOpcUaInfrastructure(
                options =>
                {
                    options.PkiRoot = ClientPkiRoot;
                    // The test server creates its certificate on first start; nobody can trust it in advance.
                    options.AutoAcceptUntrustedCertificates = true;
                },
                options =>
                {
                    if (loginRetryDelay is { } delay)
                    {
                        options.LoginRetryDelay = delay;
                    }
                }
            )
            .BuildServiceProvider();
    }

    public CapturingLoggerProvider Logs { get; } = new("client");

    /// <summary>The factory the OPC UA metrics are created with, to collect them with a <c>MetricCollector</c>.</summary>
    public IMeterFactory MeterFactory => _services.GetRequiredService<IMeterFactory>();

    /// <summary>The client all connectors share their sessions through.</summary>
    public OpcUaClient OpcUaClient => _services.GetRequiredService<OpcUaClient>();

    public static OpcUaDataSource CreateSource(
        TestOpcUaServer server,
        IEnumerable<string> paths,
        string userName = "anonymous",
        string? password = null
    )
    {
        OpcUaDataSource source = OpcUaDataSource.Create(
            "Integration test source",
            OpcUaDataSourceConfiguration.Create(
                server.EndpointUrl,
                "None",
                userName,
                password is null ? Secret.Empty : Secret.Create(password).Value
            )
        );

        foreach (string path in paths)
        {
            source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(path));
        }

        return source;
    }

    public static OpcUaDataSource CreateSource(TestOpcUaServer server, params TestVariable[] variables)
    {
        return CreateSource(server, variables.Select(TestOpcUaServer.PathOf));
    }

    /// <summary>Creates a connector through the factory the application uses.</summary>
    public IDataSourceConnector CreateConnector(OpcUaDataSource source)
    {
        return _services
            .GetServices<IDataSourceConnectorFactory>()
            .Single(factory => factory.CanCreate(source))
            .Create(source);
    }

    public ValueTask DisposeAsync()
    {
        return _services.DisposeAsync();
    }
}

internal static class DataPointStreamExtensions
{
    /// <summary>
    /// Reads from <paramref name="stream"/> until a data point matches <paramref name="predicate"/>, failing after
    /// <see cref="TestWait.Timeout"/> or when the stream ends.
    /// </summary>
    public static async Task<DataPoint> FirstMatchAsync(
        this IAsyncEnumerator<DataPoint> stream,
        Func<DataPoint, bool> predicate,
        string description
    )
    {
        using CancellationTokenSource timeout = TestWait.CreateTimeout();
        List<DataPoint> seen = [];
        string outcome = "the stream ended";

        try
        {
            while (await stream.MoveNextAsync().AsTask().WaitAsync(timeout.Token))
            {
                if (predicate(stream.Current))
                {
                    return stream.Current;
                }

                seen.Add(stream.Current);
            }
        }
        catch (OperationCanceledException) when (TestWait.TimedOut(timeout))
        {
            outcome = $"none within {TestWait.Timeout.TotalSeconds:0}s";
        }

        Assert.Fail(
            $"No data point {description}; {outcome}. Seen: "
                + string.Join(", ", seen.Select(p => $"{p.Path}={p.Value} ({p.Quality})"))
        );

        return null!;
    }
}
