using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;
using NSubstitute;

namespace AndRod.Solutions.Application.Tests.DataSources;

public class DataSourceConnectorProviderTests
{
    private readonly OpcUaDataSource _source = OpcUaDataSource.Create("Line 1");

    [Fact]
    public void Create_UsesTheFactoryThatSupportsTheSource()
    {
        IDataSourceConnector connector = Substitute.For<IDataSourceConnector>();
        IDataSourceConnectorFactory unsupported = Factory(canCreate: false);
        IDataSourceConnectorFactory supported = Factory(canCreate: true, connector);

        Result<IDataSourceConnector> result = new DataSourceConnectorProvider([unsupported, supported]).Create(_source);

        Assert.True(result.IsSuccess);
        Assert.Same(connector, result.Value);
        unsupported.DidNotReceive().Create(Arg.Any<DataSource>());
    }

    [Fact]
    public void Create_WithoutMatchingFactory_ReturnsError()
    {
        Result<IDataSourceConnector> result = new DataSourceConnectorProvider([Factory(canCreate: false)]).Create(
            _source
        );

        Assert.Equal(ResultStatus.Error, result.Status);
        Assert.Contains(nameof(OpcUaDataSource), result.Errors.Single());
    }

    private static IDataSourceConnectorFactory Factory(bool canCreate, IDataSourceConnector? connector = null)
    {
        IDataSourceConnectorFactory factory = Substitute.For<IDataSourceConnectorFactory>();
        factory.CanCreate(Arg.Any<DataSource>()).Returns(canCreate);
        factory.Create(Arg.Any<DataSource>()).Returns(connector ?? Substitute.For<IDataSourceConnector>());
        return factory;
    }
}
