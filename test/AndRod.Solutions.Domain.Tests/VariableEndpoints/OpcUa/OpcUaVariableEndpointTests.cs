using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.Tests.TestData;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.OpcUa;

public class OpcUaVariableEndpointTests
{
    [Fact]
    public void Create_SetsPath()
    {
        Assert.Equal(
            Builders.VALID_OPC_UA_PATH,
            OpcUaDataSourceVariable.Create(Builders.VALID_OPC_UA_PATH).Path
        );
    }

    [Fact]
    public void Create_NullPath_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => OpcUaDataSourceVariable.Create(null!));
    }

    [Fact]
    public void Create_AssignsInitializedId()
    {
        Assert.True(OpcUaDataSourceVariable.Create(Builders.VALID_OPC_UA_PATH).Id.IsInitialized());
    }
}
