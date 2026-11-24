using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Polling;

public class S7PlusPlcKeyTests
{
    private static S7PlusDataSourceConfiguration Configuration(string host, string password) =>
        S7PlusDataSourceConfiguration.Create(
            host,
            S7PlusSecurityMode.Tls,
            "operator",
            Secret.Rehydrate(password),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2)
        );

    [Fact]
    public void From_SameHostIgnoringCase_Equal()
    {
        Assert.Equal(
            S7PlusPlcKey.From(Configuration(" PLC1.local ", "secret")),
            S7PlusPlcKey.From(Configuration("plc1.local", "secret"))
        );
    }

    [Fact]
    public void From_OtherPassword_NotEqual()
    {
        Assert.NotEqual(
            S7PlusPlcKey.From(Configuration("plc1.local", "secret")),
            S7PlusPlcKey.From(Configuration("plc1.local", "other"))
        );
    }

    [Fact]
    public void ToString_OmitsPassword()
    {
        string text = S7PlusPlcKey.From(Configuration("plc1.local", "secret")).ToString();

        Assert.DoesNotContain("secret", text);
        Assert.Equal("operator@plc1.local (Tls)", text);
    }
}
