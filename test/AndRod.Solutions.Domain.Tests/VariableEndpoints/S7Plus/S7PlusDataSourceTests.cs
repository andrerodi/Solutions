using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.S7Plus;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.S7Plus;

public class S7PlusDataSourceTests
{
    [Fact]
    public void Create_SetsNameConfigurationAndInitializedId()
    {
        var configuration = S7PlusDataSourceConfiguration.Create();

        var source = S7PlusDataSource.Create("Line 1", configuration);

        Assert.Equal("Line 1", source.Name);
        Assert.Same(configuration, source.Configuration);
        Assert.True(source.Id.IsInitialized());
        Assert.Empty(source.S7PlusVariableEndpoints);
    }

    [Fact]
    public void Create_WithoutConfiguration_UsesDefault()
    {
        Assert.Equal("localhost", S7PlusDataSource.Create("Line 1").Configuration.Host);
    }

    [Fact]
    public void AddVariableEndpoint_SamePathTwice_AddsOnce()
    {
        var source = S7PlusDataSource.Create("Line 1");

        Assert.True(source.AddVariableEndpoint(S7PlusDataSourceVariable.Create("dbA.B")));
        Assert.False(source.AddVariableEndpoint(S7PlusDataSourceVariable.Create("dbA.B")));

        Assert.Single(source.S7PlusVariableEndpoints);
        Assert.Single(source.VariableEndpoints);
    }

    [Fact]
    public void RemoveVariableEndpoint_RemovesIt()
    {
        var source = S7PlusDataSource.Create("Line 1");
        var variable = S7PlusDataSourceVariable.Create("dbA.B");
        source.AddVariableEndpoint(variable);

        Assert.True(source.RemoveVariableEndpoint(variable));
        Assert.Empty(source.S7PlusVariableEndpoints);
    }

    [Fact]
    public void Reconfigure_ChangesValuesKeepingIdentity()
    {
        var source = S7PlusDataSource.Create("Line 1");
        var id = source.Configuration.Id;
        var password = Secret.Create("pw").Value;

        source.Reconfigure(
            "plc-02",
            S7PlusSecurityMode.LegacyChallenge,
            "op",
            password,
            TimeSpan.FromSeconds(3),
            TimeSpan.FromSeconds(6)
        );

        Assert.Equal(id, source.Configuration.Id);
        Assert.Equal("plc-02", source.Configuration.Host);
        Assert.Equal(S7PlusSecurityMode.LegacyChallenge, source.Configuration.SecurityMode);
        Assert.Equal("op", source.Configuration.UserName);
        Assert.Same(password, source.Configuration.Password);
        Assert.Equal(TimeSpan.FromSeconds(3), source.Configuration.PollInterval);
        Assert.Equal(TimeSpan.FromSeconds(6), source.Configuration.MaxPollInterval);
    }
}
