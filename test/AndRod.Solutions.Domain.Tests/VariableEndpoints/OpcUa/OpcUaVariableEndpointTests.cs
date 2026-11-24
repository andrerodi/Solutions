using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.Tests.TestData;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.OpcUa;

public class OpcUaVariableEndpointTests
{
    [Fact]
    public void Create_SetsPath()
    {
        Assert.Equal(Builders.VALID_OPC_UA_PATH, OpcUaDataSourceVariable.Create(Builders.VALID_OPC_UA_PATH).Path);
    }

    [Fact]
    public void Create_WithName_UsesTrimmedName()
    {
        Assert.Equal(
            "Temperature",
            OpcUaDataSourceVariable.Create("ns=2;s=Machine1.Temperature", " Temperature ").Name
        );
    }

    [Theory]
    [InlineData("ns=2;s=Machine1.Temperature", "Machine1.Temperature")]
    [InlineData("nsu=http://example.org/UA/;s=Tank01.Level", "Tank01.Level")]
    [InlineData("i=2258", "2258")]
    [InlineData("ns=3;s=\"DB1\".\"Motor\"", "\"DB1\".\"Motor\"")]
    [InlineData("Machine1", "Machine1")]
    public void Create_WithoutName_DerivesNameFromPath(string path, string expected)
    {
        Assert.Equal(expected, OpcUaDataSourceVariable.Create(path).Name);
        Assert.Equal(expected, OpcUaDataSourceVariable.Create(path, "  ").Name);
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
