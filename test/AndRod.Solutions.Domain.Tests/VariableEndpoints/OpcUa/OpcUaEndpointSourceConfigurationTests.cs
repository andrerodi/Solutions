using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.OpcUa;

public class OpcUaEndpointSourceConfigurationTests
{
    private static readonly Uri Url = new("opc.tcp://plc-01.local:4840");

    [Fact]
    public void Create_SetsEndpointUrlAndPasswordHash()
    {
        PasswordHash hash = PasswordHash.FromHash("hash");

        OpcUaEndpointSourceConfiguration configuration = OpcUaEndpointSourceConfiguration.Create(Url, hash);

        Assert.Equal(Url, configuration.EndpointUrl);
        Assert.Same(hash, configuration.PasswordHash);
        Assert.Equal(string.Empty, configuration.SecurityPolicy);
        Assert.Equal(string.Empty, configuration.UserName);
    }

    [Fact]
    public void Create_NullUrl_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            OpcUaEndpointSourceConfiguration.Create(null!, PasswordHash.FromHash("hash"))
        );
    }

    [Fact]
    public void Create_NullPasswordHash_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => OpcUaEndpointSourceConfiguration.Create(Url, null!));
    }

    [Fact]
    public void Create_AssignsInitializedId()
    {
        Assert.True(OpcUaEndpointSourceConfiguration.Create(Url, PasswordHash.FromHash("hash")).Id.IsInitialized());
    }
}
