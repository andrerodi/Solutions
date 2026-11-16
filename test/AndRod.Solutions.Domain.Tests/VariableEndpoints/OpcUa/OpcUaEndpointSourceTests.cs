using AndRod.Solutions.Domain.Tests.TestData;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.OpcUa;

public class OpcUaEndpointSourceTests
{
    [Fact]
    public void Create_SetsNameConfigurationAndInitializedId()
    {
        OpcUaEndpointSourceConfiguration configuration = Builders.OpcUaConfiguration();

        OpcUaEndpointSource source = OpcUaEndpointSource.Create("Line 1", configuration);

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
            OpcUaEndpointSource.Create(null!, Builders.OpcUaConfiguration())
        );
    }

    [Fact]
    public void Create_NullConfiguration_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => OpcUaEndpointSource.Create("Line 1", null!));
    }

    [Fact]
    public void AddVariableEndpoint_AddsToBothCollections()
    {
        OpcUaEndpointSource source = Builders.OpcUaSource();
        OpcUaVariableEndpoint endpoint = OpcUaVariableEndpoint.Create(Builders.VALID_OPC_UA_PATH);

        source.AddVariableEndpoint(endpoint);

        Assert.Same(endpoint, Assert.Single(source.VariableEndpoints));
        Assert.Same(endpoint, Assert.Single(source.OpcUaVariableEndpoints));
    }

    [Fact]
    public void AddVariableEndpoint_SameInstanceTwice_IsAddedOnce()
    {
        OpcUaEndpointSource source = Builders.OpcUaSource();
        OpcUaVariableEndpoint endpoint = OpcUaVariableEndpoint.Create(Builders.VALID_OPC_UA_PATH);

        source.AddVariableEndpoint(endpoint);
        source.AddVariableEndpoint(endpoint);

        Assert.Single(source.VariableEndpoints);
    }

    [Fact]
    public void AddVariableEndpoint_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Builders.OpcUaSource().AddVariableEndpoint(null!));
    }
}
