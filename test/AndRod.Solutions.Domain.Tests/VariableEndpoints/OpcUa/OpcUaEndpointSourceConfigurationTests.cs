using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.OpcUa;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.OpcUa;

public class OpcUaEndpointSourceConfigurationTests
{
    private static readonly Uri Url = new("opc.tcp://plc-01.local:4840");
    private static readonly Secret Password = Secret.Create("s3cret").Value;

    [Fact]
    public void Create_SetsAllProperties()
    {
        OpcUaDataSourceConfiguration configuration = OpcUaDataSourceConfiguration.Create(
            Url,
            "Basic256Sha256",
            "operator",
            Password
        );

        Assert.Equal(Url, configuration.EndpointUrl);
        Assert.Equal("Basic256Sha256", configuration.SecurityPolicy);
        Assert.Equal("operator", configuration.UserName);
        Assert.Same(Password, configuration.Password);
    }

    [Fact]
    public void Create_Default_IsAnonymousWithEmptyPassword()
    {
        OpcUaDataSourceConfiguration configuration = OpcUaDataSourceConfiguration.Create();

        Assert.Equal(new Uri("opc.tcp://localhost:4840"), configuration.EndpointUrl);
        Assert.Equal("None", configuration.SecurityPolicy);
        Assert.Equal("anonymous", configuration.UserName);
        Assert.Same(Secret.Empty, configuration.Password);
    }

    [Fact]
    public void Create_NullUrl_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            OpcUaDataSourceConfiguration.Create(null!, "None", "operator", Password)
        );
    }

    [Fact]
    public void Create_NullSecurityPolicy_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            OpcUaDataSourceConfiguration.Create(Url, null!, "operator", Password)
        );
    }

    [Fact]
    public void Create_NullUserName_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            OpcUaDataSourceConfiguration.Create(Url, "None", null!, Password)
        );
    }

    [Fact]
    public void Create_NullPassword_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            OpcUaDataSourceConfiguration.Create(Url, "None", "operator", null!)
        );
    }

    [Fact]
    public void Create_AssignsInitializedId()
    {
        Assert.True(
            OpcUaDataSourceConfiguration
                .Create(Url, "None", "operator", Password)
                .Id.IsInitialized()
        );
    }
}
