using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AndRod.Solutions.Web.Telemetry;

internal static class TelemetryExtensions
{
    /// <summary>The standard OpenTelemetry variable for where to send telemetry, e.g. <c>http://localhost:4317</c>.</summary>
    internal const string OTLP_ENDPOINT_KEY = "OTEL_EXPORTER_OTLP_ENDPOINT";

    /// <summary>
    /// Collects logs, metrics and traces with OpenTelemetry, and exports them over OTLP if
    /// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set (as an environment variable or in the configuration).
    /// </summary>
    /// <remarks>
    /// Without an endpoint nothing is exported, instead of every export failing against the default
    /// <c>localhost:4317</c>. The other <c>OTEL_*</c> variables (protocol, headers, service name, resource
    /// attributes) are read by the exporter as usual.
    /// </remarks>
    public static WebApplicationBuilder AddTelemetry(this WebApplicationBuilder builder)
    {
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        OpenTelemetryBuilder telemetry = builder
            .Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName))
            .WithMetrics(metrics =>
                metrics
                    // Request and Kestrel metrics.
                    .AddAspNetCoreInstrumentation()
                    .AddMeter(
                        // Built into .NET: GC, thread pool, exceptions, CPU and memory.
                        "System.Runtime",
                        "System.Net.Http",
                        "Microsoft.EntityFrameworkCore",
                        // Blazor Server: circuits, component rendering and event handling.
                        "Microsoft.AspNetCore.Components",
                        "Microsoft.AspNetCore.Components.Lifecycle",
                        "Microsoft.AspNetCore.Components.Server.Circuits",
                        // This application: AndRod.Solutions.OpcUa, AndRod.Solutions.Mqtt, ...
                        "AndRod.Solutions.*"
                    )
            )
            .WithTracing(tracing =>
                tracing
                    .AddAspNetCoreInstrumentation()
                    // A span per database command, under the mediator span of the command or query that ran it.
                    .AddEntityFrameworkCoreInstrumentation()
                    .AddSource("System.Net.Http", "Microsoft.AspNetCore.Components", "AndRod.Solutions.*")
            );

        if (!string.IsNullOrWhiteSpace(builder.Configuration[OTLP_ENDPOINT_KEY]))
        {
            telemetry.UseOtlpExporter();
        }

        return builder;
    }
}
