using AndRod.Solutions.Application.DataSources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa.DependencyInjection;

public static class DI
{
    internal const string APPLICATION_NAME = "AndRod.Solutions";

    /// <summary>
    /// Adds reading from OPC UA data sources. Requires logging to be registered (<c>AddLogging</c>). Metrics are
    /// recorded under the meter <c>AndRod.Solutions.OpcUa</c>.
    /// </summary>
    /// <param name="configureClient">
    /// Overrides the OPC UA application settings, e.g. <see cref="OpcUaClientOptions.PkiRoot"/> or
    /// <see cref="OpcUaClientOptions.AutoAcceptUntrustedCertificates"/>.
    /// </param>
    /// <param name="configureConnector">
    /// Overrides the connector settings, e.g. <see cref="OpcUaConnectorOptions.LoginRetryDelay"/>.
    /// </param>
    public static IServiceCollection AddOpcUaInfrastructure(
        this IServiceCollection services,
        Action<OpcUaClientOptions>? configureClient = null,
        Action<OpcUaConnectorOptions>? configureConnector = null
    )
    {
        services
            .AddOptions<OpcUaConnectorOptions>()
            .Configure(o => configureConnector?.Invoke(o))
            .Validate(o => o.LoginRetryDelay > TimeSpan.Zero, "OpcUa:LoginRetryDelay must be positive.")
            .ValidateOnStart();

        // Adds the OPC UA client library (IManagedSessionFactory and the application configuration).
        // https://github.com/OPCFoundation/UA-.NETStandard/blob/master/docs/DependencyInjection.md#client-feature
        services
            .AddOpcUa()
            .AddClient(options =>
            {
                options.ApplicationName = APPLICATION_NAME;
                options.ApplicationUri = $"urn:{Environment.MachineName}:{APPLICATION_NAME}";
                options.ProductUri = $"urn:{APPLICATION_NAME}";
                configureClient?.Invoke(options);
            });

        // Registers IMeterFactory unless the host already did; does nothing the second time.
        services.AddMetrics();
        services.TryAddSingleton<OpcUaMetrics>();
        services.TryAddSingleton(TimeProvider.System);
        // Singleton: one client for all connectors, so data sources of the same server share one session.
        services.TryAddSingleton<OpcUaClient>();
        // TryAddEnumerable: other protocols add their own factory; calling this twice does not add a duplicate.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IDataSourceConnectorFactory, OpcUaDataSourceConnectorFactory>()
        );

        return services;
    }
}
