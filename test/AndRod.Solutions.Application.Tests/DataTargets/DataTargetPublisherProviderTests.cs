using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using NSubstitute;

namespace AndRod.Solutions.Application.Tests.DataTargets;

public class DataTargetPublisherProviderTests
{
    private readonly MqttDataTarget _target = MqttDataTarget.Create(
        "Broker",
        MqttDataTargetConfiguration.Create(
            new Uri("mqtt://localhost"),
            [MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal("line1")]
        )
    );

    [Fact]
    public void Create_UsesTheFactoryThatSupportsTheTarget()
    {
        IDataTargetPublisher publisher = Substitute.For<IDataTargetPublisher>();
        IDataTargetPublisherFactory unsupported = Factory(canCreate: false);
        IDataTargetPublisherFactory supported = Factory(canCreate: true, publisher);

        Result<IDataTargetPublisher> result = new DataTargetPublisherProvider([unsupported, supported]).Create(_target);

        Assert.True(result.IsSuccess);
        Assert.Same(publisher, result.Value);
        unsupported.DidNotReceive().Create(Arg.Any<DataTarget>());
    }

    [Fact]
    public void Create_WithoutMatchingFactory_ReturnsError()
    {
        Result<IDataTargetPublisher> result = new DataTargetPublisherProvider([Factory(canCreate: false)]).Create(
            _target
        );

        Assert.Equal(ResultStatus.Error, result.Status);
        Assert.Contains(nameof(MqttDataTarget), result.Errors.Single());
    }

    private static IDataTargetPublisherFactory Factory(bool canCreate, IDataTargetPublisher? publisher = null)
    {
        IDataTargetPublisherFactory factory = Substitute.For<IDataTargetPublisherFactory>();
        factory.CanCreate(Arg.Any<DataTarget>()).Returns(canCreate);
        factory.Create(Arg.Any<DataTarget>()).Returns(publisher ?? Substitute.For<IDataTargetPublisher>());
        return factory;
    }
}
