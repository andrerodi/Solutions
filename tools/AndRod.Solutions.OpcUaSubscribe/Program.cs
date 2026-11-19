// Subscribes to OPC UA nodes through the project's connector and prints every change.
//
// Usage:
//   dotnet run --project tools/AndRod.Solutions.OpcUaSubscribe -- <endpoint> <nodeId> [<nodeId> ...]
//
// Example:
//   dotnet run --project tools/AndRod.Solutions.OpcUaSubscribe -- opc.tcp://sartana:50000 "ns=3;s=StepUp"
//
// Login and security come from environment variables:
//   OPCUA_USER      user name (default: anonymous)
//   OPCUA_PASSWORD  password; empty or unset means anonymous login
//   OPCUA_SECURITY  security policy, e.g. None or Basic256Sha256 (default: None)
//   OPCUA_LOGLEVEL  connector log level, e.g. Debug or Warning (default: Warning)

using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (args.Length < 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out Uri? endpoint))
{
    Console.Error.WriteLine("Usage: <endpoint> <nodeId> [<nodeId> ...]");
    Console.Error.WriteLine("  e.g. opc.tcp://sartana:50000 \"ns=3;s=Temperature\"");
    return 1;
}

string userName = Environment.GetEnvironmentVariable("OPCUA_USER") is { Length: > 0 } user
    ? user
    : "anonymous";
string password = Environment.GetEnvironmentVariable("OPCUA_PASSWORD") ?? string.Empty;
string securityPolicy = Environment.GetEnvironmentVariable("OPCUA_SECURITY")
    is { Length: > 0 } policy
    ? policy
    : "None";
LogLevel logLevel = Enum.TryParse(
    Environment.GetEnvironmentVariable("OPCUA_LOGLEVEL"),
    ignoreCase: true,
    out LogLevel level
)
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
    .BuildServiceProvider();

OpcUaDataSource source = OpcUaDataSource.Create(
    "Console subscriber",
    OpcUaDataSourceConfiguration.Create(
        endpoint,
        securityPolicy,
        userName,
        password.Length == 0 ? Secret.Empty : Secret.Create(password).Value
    )
);

foreach (string nodeId in args.Skip(1))
{
    source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(nodeId));
}

await using IDataSourceConnector connector = services
    .GetServices<IDataSourceConnectorFactory>()
    .Single(factory => factory.CanCreate(source))
    .Create(source);

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // Let the subscription shut down cleanly instead of killing the process.
    stop.Cancel();
};

Console.WriteLine(
    $"Connecting to {endpoint} (security: {securityPolicy}, user: {(password.Length == 0 ? "anonymous" : userName)})..."
);

var connected = await connector.ConnectAsync(stop.Token);
if (!connected.IsSuccess)
{
    Console.Error.WriteLine(
        $"Connect failed: {connected.Status} {string.Join("; ", connected.Errors)}"
    );
    return 2;
}

Console.WriteLine($"Connected. Subscribed to {args.Length - 1} node(s). Press Ctrl+C to stop.");

try
{
    await foreach (DataPoint point in connector.SubscribeAsync(stop.Token))
    {
        Console.WriteLine(
            $"{point.ReceivedTimestamp.ToLocalTime():HH:mm:ss.fff}  {point.Path, -30} = {Format(point.Value), -20} "
                + $"[{point.Quality}] source {point.SourceTimestamp.ToLocalTime():HH:mm:ss.fff}"
        );
    }

    if (!stop.IsCancellationRequested)
    {
        Console.Error.WriteLine("Subscription ended: the connection was closed.");
        return 3;
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    // Ctrl+C.
}

Console.WriteLine("Disconnecting...");
await connector.DisconnectAsync();
return 0;

static string Format(object? value) =>
    value switch
    {
        null => "<null>",
        string s => $"\"{s}\"",
        Array array => $"[{string.Join(", ", array.Cast<object?>().Select(Format))}]",
        _ => value.ToString() ?? string.Empty,
    };
