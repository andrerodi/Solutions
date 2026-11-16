using AndRod.Solutions.Domain.VariableEndpoints;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints;

public class StronglyTypedIdTests
{
    [Fact]
    public void EndpointSourceId_New_IsInitializedVersion7AndUnique()
    {
        EndpointSourceId id = EndpointSourceId.New();

        Assert.True(id.IsInitialized());
        Assert.Equal(7, id.Value.Version);
        Assert.NotEqual(id, EndpointSourceId.New());
    }

    [Fact]
    public void EndpointSourceConfigurationId_New_IsInitializedVersion7AndUnique()
    {
        EndpointSourceConfigurationId id = EndpointSourceConfigurationId.New();

        Assert.True(id.IsInitialized());
        Assert.Equal(7, id.Value.Version);
        Assert.NotEqual(id, EndpointSourceConfigurationId.New());
    }

    [Fact]
    public void VariableEndpointId_New_IsInitializedVersion7AndUnique()
    {
        VariableEndpointId id = VariableEndpointId.New();

        Assert.True(id.IsInitialized());
        Assert.Equal(7, id.Value.Version);
        Assert.NotEqual(id, VariableEndpointId.New());
    }

    [Fact]
    public void From_SameGuid_AreEqual()
    {
        Guid guid = Guid.CreateVersion7();

        Assert.Equal(EndpointSourceId.From(guid), EndpointSourceId.From(guid));
    }
}
