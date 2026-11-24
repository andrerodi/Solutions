using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Server;
using Opc.Ua.Server.Hosting;
using Opc.Ua.Server.UserDatabase;
using Opc.Ua.Server.UserManagement;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;

/// <summary>
/// A real OPC UA server, hosted in the test process on a free localhost port, built with the OPC Foundation
/// server library. Its address space is described by <see cref="TestOpcUaServerOptions"/>.
/// </summary>
/// <remarks>
/// <see cref="RestartAsync"/> stops it and starts a new server on the same port, like a PLC that is restarted;
/// clients see a connection loss and must open a new server session.
/// </remarks>
internal sealed class TestOpcUaServer : IAsyncDisposable
{
    public const string NAMESPACE_URI = "urn:androd:solutions:integration-tests";

    /// <summary>
    /// Shared by all servers of the test run, so the server certificate is created once and stays the same
    /// across restarts.
    /// </summary>
    private static readonly string ServerPkiRoot = Path.Combine(TestPki.Root, "server");

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    private readonly int _port;
    private ServiceProvider? _services;
    private IHostedService[] _hostedServices = [];
    private TestNodeManager? _nodeManager;

    private TestOpcUaServer(int port)
    {
        _port = port;
        EndpointUrl = new Uri($"opc.tcp://localhost:{port}/AndRodTestServer");
    }

    public Uri EndpointUrl { get; }

    /// <summary>The server's log messages, of all its starts.</summary>
    public CapturingLoggerProvider Logs { get; } = new("server");

    public TestOpcUaServerOptions Options { get; private set; } = new();

    public TestNodeManager NodeManager =>
        _nodeManager ?? throw new InvalidOperationException("The server is not running.");

    /// <summary>The path of the folder object that holds the test variables, as configured in a data source.</summary>
    public static string FolderPath => $"nsu={NAMESPACE_URI};s={TestNodeManager.FOLDER_NAME}";

    /// <summary>The path of a test variable, as configured in a data source.</summary>
    public static string PathOf(string variableName)
    {
        return $"nsu={NAMESPACE_URI};s={TestNodeManager.FOLDER_NAME}.{variableName}";
    }

    public static string PathOf(TestVariable variable)
    {
        return PathOf(variable.Name);
    }

    public static async Task<TestOpcUaServer> StartAsync(
        TestOpcUaServerOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        TestOpcUaServer server = new(GetFreePort());

        try
        {
            await server.StartCoreAsync(options ?? new TestOpcUaServerOptions(), cancellationToken);
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }

        return server;
    }

    /// <summary>Stops the server and starts a new one on the same port, optionally with another model.</summary>
    public async Task RestartAsync(
        TestOpcUaServerOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        await StopAsync();
        await StartCoreAsync(options ?? Options, cancellationToken);
    }

    public async Task StopAsync()
    {
        foreach (IHostedService hostedService in _hostedServices.Reverse())
        {
            await hostedService.StopAsync(CancellationToken.None);
        }

        _hostedServices = [];
        _nodeManager = null;

        if (_services is not null)
        {
            await _services.DisposeAsync();
            _services = null;
        }
    }

    public ValueTask DisposeAsync()
    {
        return new ValueTask(StopAsync());
    }

    private async Task StartCoreAsync(TestOpcUaServerOptions options, CancellationToken cancellationToken)
    {
        Options = options;

        ServiceCollection services = new();
        services.AddLogging(logging => logging.AddProvider(Logs).SetMinimumLevel(LogLevel.Debug));

        IOpcUaServerBuilder server = services
            .AddOpcUa()
            .AddServer(o =>
            {
                o.ApplicationName = "AndRodTestServer";
                o.ApplicationUri = "urn:localhost:AndRodTestServer";
                o.ProductUri = "urn:AndRodTestServer";
                o.PkiRoot = ServerPkiRoot;
                o.AutoAcceptUntrustedCertificates = true;
                o.IncludeUnsecurePolicyNone = true;
                o.EndpointUrls.Add(EndpointUrl.ToString());

                if (options.Users.Count > 0)
                {
                    // Encrypts the password with the server certificate, as the endpoint itself is unsecured;
                    // servers reject passwords sent in plain text.
                    o.ConfigureBuilder = builder =>
                        builder.AddUserTokenPolicy(
                            new UserTokenPolicy(UserTokenType.UserName)
                            {
                                SecurityPolicyUri = SecurityPolicies.Basic256Sha256,
                            }
                        );
                }
            })
            .AddNodeManager(new NodeManagerFactory(this, options));

        // The hosted service starts the server in the background; this runs once it accepts connections.
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        server.AddStartupTask(
            (_, _, _) =>
            {
                started.TrySetResult();
                return ValueTask.CompletedTask;
            }
        );

        if (options.Users.Count > 0)
        {
            LinqUserDatabase users = new();

            foreach ((string userName, string password) in options.Users)
            {
                users.CreateUser(userName, Encoding.UTF8.GetBytes(password), [Role.AuthenticatedUser]);
            }

            server.AddDefaultIdentityAuthenticators(o =>
            {
                o.EnableAnonymous = false;
                o.EnableUserNamePassword = true;
                o.UserDatabase = users;
                // Without it, the user name authenticator is not registered and every login is rejected with
                // BadIdentityTokenRejected, even with the right password.
                o.UserManagement = new UserManagement(users, new Opc.Ua.Range(256, 8), null, null);
            });
        }

        _services = services.BuildServiceProvider();
        _hostedServices = [.. _services.GetServices<IHostedService>()];

        foreach (IHostedService hostedService in _hostedServices)
        {
            await hostedService.StartAsync(cancellationToken);
        }

        await started.Task.WaitAsync(StartTimeout, cancellationToken);
    }

    private static int GetFreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();

        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class NodeManagerFactory(TestOpcUaServer owner, TestOpcUaServerOptions options) : INodeManagerFactory
    {
        public ArrayOf<string> NamespacesUris => [.. TestNodeManager.NamespaceUrisOf(options)];

        public INodeManager Create(IServerInternal server, ApplicationConfiguration configuration)
        {
            TestNodeManager nodeManager = new(server, configuration, options);
            owner._nodeManager = nodeManager;

            return nodeManager;
        }
    }
}
