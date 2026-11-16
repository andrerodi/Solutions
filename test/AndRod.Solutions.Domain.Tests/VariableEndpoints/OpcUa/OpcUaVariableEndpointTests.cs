using AndRod.Solutions.Domain.Tests.TestData;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.OpcUa;

public class OpcUaVariableEndpointTests
{
    [Fact]
    public void Create_SetsPath()
    {
        Assert.Equal(Builders.VALID_OPC_UA_PATH, OpcUaVariableEndpoint.Create(Builders.VALID_OPC_UA_PATH).Path);
    }

    [Fact]
    public void Create_NullPath_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => OpcUaVariableEndpoint.Create(null!));
    }

    [Fact]
    public void Create_AssignsInitializedId()
    {
        Assert.True(OpcUaVariableEndpoint.Create(Builders.VALID_OPC_UA_PATH).Id.IsInitialized());
    }
}
