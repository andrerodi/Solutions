using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.Tests.Sessions;

public class OpcUaSessionKeyTests
{
    private static OpcUaDataSourceConfiguration Configuration(
        string url = "opc.tcp://plc1:4840",
        string securityPolicy = "None",
        string userName = "anonymous",
        string password = ""
    )
    {
        return OpcUaDataSourceConfiguration.Create(new Uri(url), securityPolicy, userName, Secret.Rehydrate(password));
    }

    [Fact]
    public void From_SameServerAndLogin_IsEqual()
    {
        Assert.Equal(
            OpcUaSessionKey.From(Configuration(userName: "operator", password: "pw")),
            OpcUaSessionKey.From(Configuration(userName: "operator", password: "pw"))
        );
    }

    [Theory]
    [InlineData("opc.tcp://PLC1:4840")]
    [InlineData("opc.tcp://plc1:4840/")]
    public void From_EquivalentUrls_IsEqual(string url)
    {
        Assert.Equal(OpcUaSessionKey.From(Configuration()), OpcUaSessionKey.From(Configuration(url)));
    }

    [Fact]
    public void From_DifferentServer_IsNotEqual()
    {
        Assert.NotEqual(
            OpcUaSessionKey.From(Configuration("opc.tcp://plc1:4840")),
            OpcUaSessionKey.From(Configuration("opc.tcp://plc2:4840"))
        );
    }

    [Fact]
    public void From_DifferentPort_IsNotEqual()
    {
        Assert.NotEqual(
            OpcUaSessionKey.From(Configuration("opc.tcp://plc1:4840")),
            OpcUaSessionKey.From(Configuration("opc.tcp://plc1:4841"))
        );
    }

    [Fact]
    public void From_DifferentUser_IsNotEqual()
    {
        Assert.NotEqual(
            OpcUaSessionKey.From(Configuration(userName: "operator", password: "pw")),
            OpcUaSessionKey.From(Configuration(userName: "admin", password: "pw"))
        );
    }

    [Fact]
    public void From_DifferentPassword_IsNotEqual()
    {
        Assert.NotEqual(
            OpcUaSessionKey.From(Configuration(userName: "operator", password: "pw1")),
            OpcUaSessionKey.From(Configuration(userName: "operator", password: "pw2"))
        );
    }

    [Fact]
    public void From_DifferentSecurityPolicy_IsNotEqual()
    {
        Assert.NotEqual(
            OpcUaSessionKey.From(Configuration(securityPolicy: "None")),
            OpcUaSessionKey.From(Configuration(securityPolicy: "Basic256Sha256"))
        );
    }

    [Fact]
    public void From_EmptyPassword_IsAnonymousWhateverTheUserName()
    {
        OpcUaSessionKey a = OpcUaSessionKey.From(Configuration(userName: "anonymous"));
        OpcUaSessionKey b = OpcUaSessionKey.From(Configuration(userName: "someone"));

        Assert.True(a.IsAnonymous);
        Assert.Equal(a, b);
    }

    [Theory]
    [InlineData("None")]
    [InlineData("none")]
    [InlineData(" NONE ")]
    [InlineData("http://opcfoundation.org/UA/SecurityPolicy#none")]
    public void From_PolicyNone_UsesSecurityModeNone(string policy)
    {
        OpcUaSessionKey key = OpcUaSessionKey.From(Configuration(securityPolicy: policy));

        Assert.Equal(MessageSecurityMode.None, key.SecurityMode);
        Assert.Equal(SecurityPolicies.None, key.SecurityPolicyUri);
    }

    [Theory]
    [InlineData("Basic256Sha256")]
    [InlineData("basic256sha256")]
    [InlineData("http://opcfoundation.org/UA/SecurityPolicy#Basic256Sha256")]
    public void From_SecurePolicyNameOrUri_UsesSignAndEncrypt(string policy)
    {
        OpcUaSessionKey key = OpcUaSessionKey.From(Configuration(securityPolicy: policy));

        Assert.Equal(MessageSecurityMode.SignAndEncrypt, key.SecurityMode);
        Assert.Equal(SecurityPolicies.Basic256Sha256, key.SecurityPolicyUri);
    }

    [Fact]
    public void ToString_DoesNotContainPasswordOrHash()
    {
        OpcUaSessionKey key = OpcUaSessionKey.From(Configuration(userName: "operator", password: "s3cret"));

        string text = key.ToString();

        Assert.DoesNotContain("s3cret", text);
        Assert.DoesNotContain(key.PasswordHash, text);
        Assert.Contains("operator", text);
    }
}
