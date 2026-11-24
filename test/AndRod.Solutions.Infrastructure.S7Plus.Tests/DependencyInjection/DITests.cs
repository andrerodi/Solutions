using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Application.DependencyInjection;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.DependencyInjection;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.DependencyInjection;

public class DITests
{
    [Fact]
    public async Task DI_RegistersFactoryOnce_WhenCalledTwice()
    {
        await using ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddS7PlusInfrastructure()
            .AddS7PlusInfrastructure()
            .BuildServiceProvider();

        IDataSourceConnectorFactory factory = Assert.Single(provider.GetServices<IDataSourceConnectorFactory>());
        Assert.IsType<S7PlusDataSourceConnectorFactory>(factory);
        Assert.Same(provider.GetRequiredService<S7PlusPollerPool>(), provider.GetRequiredService<S7PlusPollerPool>());
    }

    [Fact]
    public async Task DI_RegistersPollBudgetCheck()
    {
        await using ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddS7PlusInfrastructure()
            .AddS7PlusInfrastructure()
            .BuildServiceProvider();

        IS7PlusPollBudgetCheck check = Assert.Single(provider.GetServices<IS7PlusPollBudgetCheck>());
        Assert.IsType<S7PlusPollBudgetCheck>(check);
    }

    [Fact]
    public async Task DI_ProvidesConnectorForS7PlusDataSource()
    {
        await using ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddApplicationServices()
            .AddS7PlusInfrastructure()
            .BuildServiceProvider();
        S7PlusDataSource source = S7PlusDataSource.Create("Press");

        Result<IDataSourceConnector> result = provider.GetRequiredService<DataSourceConnectorProvider>().Create(source);

        Assert.True(result.IsSuccess);
        await using IDataSourceConnector connector = result.Value;
        Assert.IsType<S7PlusDataSourceConnector>(connector);
        Assert.Equal(source.Id, connector.SourceId);
    }
}
