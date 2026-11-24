using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Application.DependencyInjection;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Infrastructure.Mqtt.DependencyInjection;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.Mqtt.Tests.DependencyInjection;

public class DITests
{
    [Fact]
    public async Task AddMqttInfrastructure_ProvidesPublisherForMqttDataTarget()
    {
        await using ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddApplicationServices()
            .AddMqttInfrastructure()
            .BuildServiceProvider();
        MqttDataTarget target = MqttDataTarget.Create(
            "Broker",
            MqttDataTargetConfiguration.Create(
                new Uri("mqtt://localhost"),
                [MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal("line1")]
            )
        );

        Result<IDataTargetPublisher> result = provider.GetRequiredService<DataTargetPublisherProvider>().Create(target);

        Assert.True(result.IsSuccess);
        await using IDataTargetPublisher publisher = result.Value;
        Assert.IsType<MqttDataTargetPublisher>(publisher);
        Assert.Equal(target.Id, publisher.TargetId);
    }

    [Fact]
    public void AddMqttInfrastructure_CalledTwice_RegistersFactoryOnce()
    {
        using ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddMqttInfrastructure()
            .AddMqttInfrastructure()
            .BuildServiceProvider();

        Assert.Single(provider.GetServices<IDataTargetPublisherFactory>());
    }

    [Fact]
    public void MultipleTargets_GetSeparatePublishersFromTheSameFactory()
    {
        using ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddApplicationServices()
            .AddMqttInfrastructure()
            .BuildServiceProvider();
        DataTargetPublisherProvider publishers = provider.GetRequiredService<DataTargetPublisherProvider>();
        MqttDataTarget plant = MqttDataTarget.Create(
            "Plant",
            MqttDataTargetConfiguration.Create(new Uri("mqtt://plant"), [MqttTopicLevel.Literal("plant")])
        );
        MqttDataTarget cloud = MqttDataTarget.Create(
            "Cloud",
            MqttDataTargetConfiguration.Create(new Uri("mqtts://cloud"), [MqttTopicLevel.Literal("cloud")])
        );

        IDataTargetPublisher plantPublisher = publishers.Create(plant).Value;
        IDataTargetPublisher cloudPublisher = publishers.Create(cloud).Value;

        Assert.NotSame(plantPublisher, cloudPublisher);
        Assert.Equal(plant.Id, plantPublisher.TargetId);
        Assert.Equal(cloud.Id, cloudPublisher.TargetId);
    }
}
