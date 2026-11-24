using AndRod.Solutions.Domain.DataSources;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints;

public class StronglyTypedIdTests
{
    [Fact]
    public void EndpointSourceId_New_IsInitializedVersion7AndUnique()
    {
        DataSourceId id = DataSourceId.New();

        Assert.True(id.IsInitialized());
        Assert.Equal(7, id.Value.Version);
        Assert.NotEqual(id, DataSourceId.New());
    }

    [Fact]
    public void EndpointSourceConfigurationId_New_IsInitializedVersion7AndUnique()
    {
        DataSourceConfigurationId id = DataSourceConfigurationId.New();

        Assert.True(id.IsInitialized());
        Assert.Equal(7, id.Value.Version);
        Assert.NotEqual(id, DataSourceConfigurationId.New());
    }

    [Fact]
    public void VariableEndpointId_New_IsInitializedVersion7AndUnique()
    {
        DataSourceVariableId id = DataSourceVariableId.New();

        Assert.True(id.IsInitialized());
        Assert.Equal(7, id.Value.Version);
        Assert.NotEqual(id, DataSourceVariableId.New());
    }

    [Fact]
    public void From_SameGuid_AreEqual()
    {
        Guid guid = Guid.CreateVersion7();

        Assert.Equal(DataSourceId.From(guid), DataSourceId.From(guid));
    }
}
