using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.Tests.TestData;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.OpcUa;

public class OpcUaEndpointSourceTests
{
    [Fact]
    public void Create_SetsNameConfigurationAndInitializedId()
    {
        OpcUaDataSourceConfiguration configuration = Builders.OpcUaConfiguration();

        OpcUaDataSource source = OpcUaDataSource.Create("Line 1", configuration);

        Assert.Equal("Line 1", source.Name);
        Assert.Same(configuration, source.Configuration);
        Assert.True(source.Id.IsInitialized());
        Assert.Empty(source.VariableEndpoints);
        Assert.Empty(source.DequeueDomainEvents());
    }

    [Fact]
    public void Create_TwoSources_HaveDifferentIds()
    {
        Assert.NotEqual(Builders.OpcUaSource().Id, Builders.OpcUaSource().Id);
    }

    [Fact]
    public void Create_NullName_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            OpcUaDataSource.Create(null!, Builders.OpcUaConfiguration())
        );
    }

    [Fact]
    public void Create_NullConfiguration_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => OpcUaDataSource.Create("Line 1", null!));
    }

    [Fact]
    public void AddVariableEndpoint_AddsToBothCollections()
    {
        OpcUaDataSource source = Builders.OpcUaSource();
        OpcUaDataSourceVariable endpoint = OpcUaDataSourceVariable.Create(
            Builders.VALID_OPC_UA_PATH
        );

        source.AddVariableEndpoint(endpoint);

        Assert.Same(endpoint, Assert.Single(source.VariableEndpoints));
        Assert.Same(endpoint, Assert.Single(source.OpcUaVariableEndpoints));
    }

    [Fact]
    public void AddVariableEndpoint_SameInstanceTwice_IsAddedOnce()
    {
        OpcUaDataSource source = Builders.OpcUaSource();
        OpcUaDataSourceVariable endpoint = OpcUaDataSourceVariable.Create(
            Builders.VALID_OPC_UA_PATH
        );

        source.AddVariableEndpoint(endpoint);
        source.AddVariableEndpoint(endpoint);

        Assert.Single(source.VariableEndpoints);
    }

    [Fact]
    public void AddVariableEndpoint_SamePathTwice_IsAddedOnce()
    {
        OpcUaDataSource source = Builders.OpcUaSource();
        OpcUaDataSourceVariable first = OpcUaDataSourceVariable.Create(Builders.VALID_OPC_UA_PATH);

        Assert.True(source.AddVariableEndpoint(first));
        Assert.False(source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(Builders.VALID_OPC_UA_PATH)));

        Assert.Same(first, Assert.Single(source.VariableEndpoints));
    }

    [Fact]
    public void RemoveVariableEndpoint_RemovesIt()
    {
        OpcUaDataSource source = Builders.OpcUaSource();
        OpcUaDataSourceVariable endpoint = OpcUaDataSourceVariable.Create(Builders.VALID_OPC_UA_PATH);
        source.AddVariableEndpoint(endpoint);

        Assert.True(source.RemoveVariableEndpoint(endpoint));
        Assert.False(source.RemoveVariableEndpoint(endpoint));

        Assert.Empty(source.VariableEndpoints);
    }

    [Fact]
    public void AddVariableEndpoint_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            Builders.OpcUaSource().AddVariableEndpoint(null!)
        );
    }
}
