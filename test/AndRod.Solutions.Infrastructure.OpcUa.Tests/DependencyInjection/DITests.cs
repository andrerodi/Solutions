using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DependencyInjection;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.DependencyInjection;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.OpcUa.Tests.DependencyInjection;

public class DITests
{
    [Fact]
    public async Task AddOpcUaInfrastructure_ProvidesConnectorForOpcUaDataSource()
    {
        await using ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddApplicationServices()
            .AddOpcUaInfrastructure()
            .BuildServiceProvider();
        OpcUaDataSource source = OpcUaDataSource.Create("Line 1");

        Result<IDataSourceConnector> result = provider.GetRequiredService<DataSourceConnectorProvider>().Create(source);

        Assert.True(result.IsSuccess);
        await using IDataSourceConnector connector = result.Value;
        Assert.IsType<OpcUaDataSourceConnector>(connector);
        Assert.Equal(source.Id, connector.SourceId);
    }

    [Fact]
    public async Task AddOpcUaInfrastructure_RegistersOneSharedClient()
    {
        await using ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddOpcUaInfrastructure()
            .BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<OpcUaClient>(), provider.GetRequiredService<OpcUaClient>());
        Assert.NotNull(provider.GetRequiredService<Opc.Ua.Client.IManagedSessionFactory>());
    }
}
