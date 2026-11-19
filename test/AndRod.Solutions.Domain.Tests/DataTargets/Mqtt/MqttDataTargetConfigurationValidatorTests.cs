using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using FluentValidation;
using FluentValidation.Results;

namespace AndRod.Solutions.Domain.Tests.DataTargets.Mqtt;

public class MqttDataTargetConfigurationTopicTests
{
    private readonly MqttDataTargetConfigurationValidator _validator = new(
        new InlineValidator<DataTargetConfiguration>()
    );

    private ValidationResult Validate(params MqttTopicLevel[] levels) =>
        _validator.Validate(
            MqttDataTargetConfiguration.Create(new Uri("mqtt://broker.local"), levels)
        );

    public static TheoryData<MqttTopicLevel[]> ValidTopics =>
        new()
        {
            { [MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal("line1")] },
            { [MqttTopicLevel.Literal("plant"), MqttTopicLevel.SourceId, MqttTopicLevel.VariableId] },
            { [MqttTopicLevel.Path] },
        };

    [Theory]
    [MemberData(nameof(ValidTopics))]
    public void ValidTopic_IsValid(MqttTopicLevel[] levels)
    {
        Assert.True(Validate(levels).IsValid);
    }

    [Fact]
    public void NoLevels_ReportsError()
    {
        ValidationFailure error = Assert.Single(Validate().Errors);

        Assert.Equal("Topic must have at least one level.", error.ErrorMessage);
    }

    [Theory]
    [InlineData("line/1")]
    [InlineData("line+")]
    [InlineData("#")]
    [InlineData("a\0b")]
    public void TextWithReservedCharacter_ReportsError(string text)
    {
        ValidationFailure error = Assert.Single(
            Validate(MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal(text)).Errors
        );

        Assert.Equal("Topic level text must not contain '/', '+', '#' or NUL.", error.ErrorMessage);
    }

    [Fact]
    public void EmptyText_ReportsError()
    {
        ValidationFailure error = Assert.Single(
            Validate(MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal("")).Errors
        );

        Assert.Equal("Topic level text must not be empty.", error.ErrorMessage);
    }

    [Fact]
    public void LeadingDollar_ReportsError()
    {
        ValidationFailure error = Assert.Single(Validate(MqttTopicLevel.Literal("$SYS")).Errors);

        Assert.Equal(
            "Topic must not start with '$'; such topics are reserved for the broker.",
            error.ErrorMessage
        );
    }

    [Fact]
    public void UnknownKind_ReportsError()
    {
        ValidationFailure error = Assert.Single(
            Validate(MqttTopicLevel.Create((MqttTopicLevelKind)42)).Errors
        );

        Assert.Equal("Topic level kind '42' is unknown.", error.ErrorMessage);
    }
}

public class MqttTopicLevelTests
{
    [Fact]
    public void Create_IgnoresTextForPerValueKinds()
    {
        Assert.Equal(MqttTopicLevel.SourceId, MqttTopicLevel.Create(MqttTopicLevelKind.SourceId, "ignored"));
        Assert.Null(MqttTopicLevel.Create(MqttTopicLevelKind.Path, "ignored").Text);
    }

    [Fact]
    public void Create_Text_KeepsText()
    {
        Assert.Equal(MqttTopicLevel.Literal("plant"), MqttTopicLevel.Create(MqttTopicLevelKind.Text, "plant"));
    }

    [Fact]
    public void TopicDisplay_JoinsLevelsWithPlaceholdersForPerValueLevels()
    {
        MqttDataTargetConfiguration configuration = MqttDataTargetConfiguration.Create(
            new Uri("mqtt://broker.local"),
            [MqttTopicLevel.Literal("plant"), MqttTopicLevel.SourceId, MqttTopicLevel.VariableId, MqttTopicLevel.Path]
        );

        Assert.Equal("plant/{sourceId}/{variableId}/{path}", configuration.TopicDisplay);
    }
}
