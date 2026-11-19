#!/usr/bin/env -S dotnet run
// Subscribes to OPC UA nodes through the project's connector and publishes every change to an
// MQTT broker through the project's MQTT publisher.
//
// Usage:
//   dotnet run tools/AndRod.Solutions.OpcUaToMqtt/OpcUaToMqtt.cs -- <opcEndpoint> <mqttBroker> <nodeId> [<nodeId> ...]
//
// Example:
//   dotnet run tools/AndRod.Solutions.OpcUaToMqtt/OpcUaToMqtt.cs -- opc.tcp://sartana:50000 mqtt://sartana:1883 "ns=3;s=StepUp"
//
// Environment variables:
//   MQTT_TOPIC      topic levels separated by '/' (default: androd/{path}); a level that is exactly
//                   {sourceId}, {variableId} or {path} is filled in per value, any other level is fixed text
//   OPCUA_USER      user name (default: anonymous)
//   OPCUA_PASSWORD  password; empty or unset means anonymous login
//   OPCUA_SECURITY  security policy, e.g. None or Basic256Sha256 (default: None)
//   LOGLEVEL        log level, e.g. Debug or Warning (default: Warning)

#:project ../../src/AndRod.Solutions.Infrastructure.OpcUa/AndRod.Solutions.Infrastructure.OpcUa.csproj
#:project ../../src/AndRod.Solutions.Infrastructure.Mqtt/AndRod.Solutions.Infrastructure.Mqtt.csproj
#:package Microsoft.Extensions.DependencyInjection@10.0.15
#:package Microsoft.Extensions.Logging.Console@10.0.15
// File-based apps default to Native AOT, which disables the reflection-based JSON the MQTT publisher uses.
#:property PublishAot=false

using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Infrastructure.Mqtt.DependencyInjection;
using AndRod.Solutions.Infrastructure.OpcUa.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (
    args.Length < 3
    || !Uri.TryCreate(args[0], UriKind.Absolute, out Uri? endpoint)
    || !Uri.TryCreate(args[1], UriKind.Absolute, out Uri? broker)
)
{
    Console.Error.WriteLine("Usage: <opcEndpoint> <mqttBroker> <nodeId> [<nodeId> ...]");
    Console.Error.WriteLine("  e.g. opc.tcp://sartana:50000 mqtt://sartana:1883 \"ns=3;s=StepUp\"");
    return 1;
}

string topic = Env("MQTT_TOPIC") ?? "androd/{path}";
string userName = Env("OPCUA_USER") ?? "anonymous";
string password = Env("OPCUA_PASSWORD") ?? string.Empty;
string securityPolicy = Env("OPCUA_SECURITY") ?? "None";
LogLevel logLevel = Enum.TryParse(Env("LOGLEVEL"), ignoreCase: true, out LogLevel level)
    ? level
    : LogLevel.Warning;

await using ServiceProvider services = new ServiceCollection()
    .AddLogging(logging =>
        logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(logLevel)
    )
    .AddOpcUaInfrastructure(options =>
    {
        // Keep the client certificate next to the tool instead of the default location.
        options.PkiRoot = Path.Combine(AppContext.BaseDirectory, "pki");
        // Homelab only: trust the server's self-signed certificate without importing it first.
        options.AutoAcceptUntrustedCertificates = true;
    })
    .AddMqttInfrastructure()
    .AddSingleton<DataTargetPublisherProvider>()
    .BuildServiceProvider();

OpcUaDataSource source = OpcUaDataSource.Create(
    "Console bridge",
    OpcUaDataSourceConfiguration.Create(
        endpoint,
        securityPolicy,
        userName,
        password.Length == 0 ? Secret.Empty : Secret.Create(password).Value
    )
);

foreach (string nodeId in args.Skip(2))
{
    source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(nodeId));
}

MqttDataTarget target = MqttDataTarget.Create(
    "Homelab broker",
    MqttDataTargetConfiguration.Create(broker, ParseTopicLevels(topic))
);

await using IDataSourceConnector connector = services
    .GetServices<IDataSourceConnectorFactory>()
    .Single(factory => factory.CanCreate(source))
    .Create(source);

await using IDataTargetPublisher publisher = services
    .GetRequiredService<DataTargetPublisherProvider>()
    .Create(target)
    .Value;

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // Shut down cleanly instead of killing the process.
    stop.Cancel();
};

Console.WriteLine($"Connecting to MQTT broker {broker}...");
var mqttConnected = await publisher.ConnectAsync(stop.Token);
if (!mqttConnected.IsSuccess)
{
    Console.Error.WriteLine($"MQTT connect failed: {string.Join("; ", mqttConnected.Errors)}");
    return 2;
}

Console.WriteLine($"Connecting to OPC UA {endpoint} (security: {securityPolicy})...");
var opcConnected = await connector.ConnectAsync(stop.Token);
if (!opcConnected.IsSuccess)
{
    Console.Error.WriteLine($"OPC UA connect failed: {string.Join("; ", opcConnected.Errors)}");
    return 2;
}

Console.WriteLine(
    $"Forwarding {args.Length - 2} node(s) to {broker} topic '{topic}'. Press Ctrl+C to stop."
);

// NaN/Infinity are common for bad sensor readings; the default options would throw on them.
System.Text.Json.JsonSerializerOptions consoleJson = new()
{
    NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
};

try
{
    await foreach (DataPoint point in connector.SubscribeAsync(stop.Token))
    {
        var published = await publisher.PublishAsync([point], stop.Token);
        Console.WriteLine(
            $"{point.ReceivedTimestamp.ToLocalTime():HH:mm:ss.fff}  {point.Path, -30} = {System.Text.Json.JsonSerializer.Serialize(point.Value, consoleJson), -20} "
                + (
                    published.IsSuccess
                        ? "-> published"
                        : $"!! {string.Join("; ", published.Errors)}"
                )
        );
    }

    if (!stop.IsCancellationRequested)
    {
        Console.Error.WriteLine("Subscription ended: the OPC UA connection was closed.");
        return 3;
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    // Ctrl+C.
}

Console.WriteLine("Disconnecting...");
await connector.DisconnectAsync();
await publisher.DisconnectAsync();
return 0;

static string? Env(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

// Splits "androd/{sourceId}/{path}" into one MqttTopicLevel per '/'-separated level.
static IEnumerable<MqttTopicLevel> ParseTopicLevels(string topic) =>
    topic
        .Split(MqttDataTargetConfiguration.TopicLevelSeparator)
        .Select(level =>
            level switch
            {
                "{sourceId}" => MqttTopicLevel.SourceId,
                "{variableId}" => MqttTopicLevel.VariableId,
                "{path}" => MqttTopicLevel.Path,
                _ => MqttTopicLevel.Literal(level),
            }
        );
