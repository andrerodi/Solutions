using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using AndRod.Solutions.Domain.Tests.TestData;

namespace AndRod.Solutions.Domain.Tests.DataTargets.RabbitMq;

public class RabbitMqDataTargetConfigurationTests
{
    private static readonly Uri Url = new(Builders.RABBIT_MQ_URL);

    [Fact]
    public void Create_SetsBrokerUrlExchangeAndRoutingKey()
    {
        RabbitMqDataTargetConfiguration configuration = RabbitMqDataTargetConfiguration.Create(
            Url,
            "telemetry",
            "line1.temperature"
        );

        Assert.Equal(Url, configuration.BrokerUrl);
        Assert.Equal("telemetry", configuration.Exchange);
        Assert.Equal("line1.temperature", configuration.RoutingKey);
    }

    [Fact]
    public void Create_AssignsInitializedUniqueId()
    {
        RabbitMqDataTargetConfiguration first = Builders.RabbitMqConfiguration();

        Assert.True(first.Id.IsInitialized());
        Assert.NotEqual(first.Id, Builders.RabbitMqConfiguration().Id);
    }

    [Fact]
    public void Create_NullBrokerUrl_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            RabbitMqDataTargetConfiguration.Create(null!, "telemetry", "key")
        );
    }

    [Fact]
    public void Create_NullExchange_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            RabbitMqDataTargetConfiguration.Create(Url, null!, "key")
        );
    }

    [Fact]
    public void Create_NullRoutingKey_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            RabbitMqDataTargetConfiguration.Create(Url, "telemetry", null!)
        );
    }
}

public class RabbitMqDataTargetTests
{
    [Fact]
    public void Create_SetsNameConfigurationAndInitializedId()
    {
        RabbitMqDataTargetConfiguration configuration = Builders.RabbitMqConfiguration();

        RabbitMqDataTarget target = RabbitMqDataTarget.Create("Plant Broker", configuration);

        Assert.Equal("Plant Broker", target.Name);
        Assert.Same(configuration, target.Configuration);
        Assert.Same(configuration, ((DataTarget)target).Configuration);
        Assert.True(target.Id.IsInitialized());
        Assert.Empty(target.DequeueDomainEvents());
    }

    [Fact]
    public void Create_TwoTargets_HaveDifferentIds()
    {
        Assert.NotEqual(Builders.RabbitMqTarget().Id, Builders.RabbitMqTarget().Id);
    }

    [Fact]
    public void Create_NullName_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            RabbitMqDataTarget.Create(null!, Builders.RabbitMqConfiguration())
        );
    }

    [Fact]
    public void Create_NullConfiguration_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => RabbitMqDataTarget.Create("Plant Broker", null!));
    }
}
