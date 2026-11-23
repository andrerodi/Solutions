using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using FluentValidation;
using FluentValidation.Results;

namespace AndRod.Solutions.Domain.Tests.DataTargets.Mqtt;

public class MqttDataTargetQualityTests
{
    private static readonly MqttTopicLevel[] Topic = [MqttTopicLevel.Literal("plant"), MqttTopicLevel.VariableName];

    private readonly MqttDataTargetConfigurationValidator _validator = new(
        new InlineValidator<DataTargetConfiguration>()
    );

    private static MqttDataTargetConfiguration Configuration(
        DataQuality minimumQuality = DataQuality.Good,
        params MqttTopicLevel[] rejectedTopicLevels
    ) => MqttDataTargetConfiguration.Create(new Uri("mqtt://broker.local"), Topic, minimumQuality, rejectedTopicLevels);

    [Theory]
    [InlineData(DataQuality.Good, DataQuality.Good, true)]
    [InlineData(DataQuality.Good, DataQuality.Uncertain, false)]
    [InlineData(DataQuality.Good, DataQuality.Bad, false)]
    [InlineData(DataQuality.Uncertain, DataQuality.Uncertain, true)]
    [InlineData(DataQuality.Uncertain, DataQuality.Bad, false)]
    [InlineData(DataQuality.Bad, DataQuality.Bad, true)]
    public void Accepts_ValuesUpToTheMinimumQuality(DataQuality minimum, DataQuality quality, bool expected)
    {
        Assert.Equal(expected, Configuration(minimum).Accepts(quality));
    }

    [Fact]
    public void Default_DropsRejectedValues()
    {
        MqttDataTargetConfiguration configuration = Configuration();

        Assert.Equal(DataQuality.Good, configuration.MinimumQuality);
        Assert.False(configuration.PublishesRejectedValues);
        Assert.False(configuration.Forwards(DataQuality.Bad));
    }

    [Fact]
    public void WithRejectedTopic_ForwardsRejectedValues()
    {
        MqttDataTargetConfiguration configuration = Configuration(DataQuality.Good, MqttTopicLevel.Literal("rejected"));

        Assert.True(configuration.PublishesRejectedValues);
        Assert.True(configuration.Forwards(DataQuality.Bad));
        Assert.False(configuration.Accepts(DataQuality.Bad));
    }

    [Fact]
    public void Reconfigure_ChangesMinimumQualityAndRejectedTopic()
    {
        MqttDataTarget target = MqttDataTarget.Create("Broker", Configuration());

        target.Reconfigure(
            new Uri("mqtt://broker.local"),
            Topic,
            DataQuality.Uncertain,
            [MqttTopicLevel.Literal("rejected")]
        );

        Assert.Equal(DataQuality.Uncertain, target.Configuration.MinimumQuality);
        Assert.Equal([MqttTopicLevel.Literal("rejected")], target.Configuration.RejectedTopicLevels);
    }

    [Fact]
    public void RejectedTopic_IsValid()
    {
        Assert.True(_validator.Validate(Configuration(DataQuality.Good, MqttTopicLevel.Literal("rejected"))).IsValid);
    }

    [Fact]
    public void RejectedTopicEqualToTopic_ReportsError()
    {
        ValidationFailure error = Assert.Single(_validator.Validate(Configuration(DataQuality.Good, Topic)).Errors);

        Assert.Equal("Rejected values' topic must differ from the topic.", error.ErrorMessage);
    }

    [Fact]
    public void RejectedTopicWithLeadingDollar_ReportsError()
    {
        ValidationFailure error = Assert.Single(
            _validator.Validate(Configuration(DataQuality.Good, MqttTopicLevel.Literal("$SYS"))).Errors
        );

        Assert.Equal(
            "Rejected values' topic must not start with '$'; such topics are reserved for the broker.",
            error.ErrorMessage
        );
    }

    [Fact]
    public void RejectedTopicWithReservedCharacter_ReportsError()
    {
        ValidationFailure error = Assert.Single(
            _validator.Validate(Configuration(DataQuality.Good, MqttTopicLevel.Literal("a/b"))).Errors
        );

        Assert.Equal("Topic level text must not contain '/', '+', '#' or NUL.", error.ErrorMessage);
    }
}
