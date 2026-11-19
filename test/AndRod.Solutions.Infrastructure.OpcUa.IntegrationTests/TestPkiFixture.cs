using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Client;
using AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;
using Ardalis.Result;

[assembly: AssemblyFixture(typeof(TestPkiFixture))]

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>
/// Creates the certificates of the test server and client before the first test, and deletes the certificate
/// stores of the test run after the last.
/// </summary>
/// <remarks>
/// Test classes run in parallel and share the stores in <see cref="TestPki"/>; without this, the first server and
/// client of each class would create their certificates in the same stores at the same time.
/// </remarks>
public sealed class TestPkiFixture : IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        // Connecting once creates both certificates.
        await using TestOpcUaServer server = await TestOpcUaServer.StartAsync();
        await using TestClient client = new();
        await using IDataSourceConnector connector = client.CreateConnector(
            TestClient.CreateSource(server, TestOpcUaServerOptions.Temperature)
        );

        Result result = await connector.ConnectAsync();

        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(
                "Could not create the certificates of the test run: " + string.Join("; ", result.Errors)
            );
        }
    }

    public ValueTask DisposeAsync()
    {
        TestPki.Delete();

        return ValueTask.CompletedTask;
    }
}
