using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using AndRod.Solutions.Domain.DependencyInjection;
using AndRod.Solutions.Domain.Tests.TestData;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Domain.Tests.DataTargets.RabbitMq;

public class RabbitMqDataTargetConfigurationValidatorTests
{
    private readonly RabbitMqDataTargetConfigurationValidator _validator = new(
        new InlineValidator<DataTargetConfiguration>()
    );

    [Theory]
    [InlineData("amqp://broker.local")]
    [InlineData("amqp://user:pass@broker.local:5672/plant")]
    [InlineData("amqps://broker.local:5671/")]
    public void ValidBrokerUrl_IsValid(string url)
    {
        Assert.True(_validator.Validate(Builders.RabbitMqConfiguration(url)).IsValid);
    }

    [Theory]
    [InlineData("mqtt://broker.local:1883")]
    [InlineData("http://broker.local")]
    [InlineData("relative/path")]
    public void InvalidBrokerUrl_ReportsError(string url)
    {
        ValidationResult result = _validator.Validate(Builders.RabbitMqConfiguration(url));

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Broker URL must use the 'amqp' or 'amqps' scheme."
        );
    }

    [Fact]
    public void DefaultExchange_IsValid()
    {
        Assert.True(
            _validator
                .Validate(
                    Builders.RabbitMqConfiguration(
                        exchange: RabbitMqDataTargetConfiguration.DefaultExchange
                    )
                )
                .IsValid
        );
    }

    [Fact]
    public void TooLongExchange_ReportsError()
    {
        ValidationResult result = _validator.Validate(
            Builders.RabbitMqConfiguration(exchange: new string('a', 256))
        );

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Exchange must not exceed 255 bytes (UTF-8)."
        );
    }

    [Fact]
    public void EmptyRoutingKey_ReportsError()
    {
        ValidationResult result = _validator.Validate(
            Builders.RabbitMqConfiguration(routingKey: string.Empty)
        );

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Routing key must not be empty.");
    }

    [Fact]
    public void TooLongRoutingKey_ReportsError()
    {
        ValidationResult result = _validator.Validate(
            Builders.RabbitMqConfiguration(routingKey: new string('a', 256))
        );

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Routing key must not exceed 255 bytes (UTF-8)."
        );
    }

    [Fact]
    public void RoutingKeyOver255Bytes_ReportsError_EvenIfUnder255Characters()
    {
        // 128 characters, 256 UTF-8 bytes.
        ValidationResult result = _validator.Validate(
            Builders.RabbitMqConfiguration(routingKey: new string('ä', 128))
        );

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Routing key must not exceed 255 bytes (UTF-8)."
        );
    }

    [Fact]
    public void MaxLengthExchangeAndRoutingKey_AreValid()
    {
        Assert.True(
            _validator
                .Validate(
                    Builders.RabbitMqConfiguration(
                        exchange: new string('a', 255),
                        routingKey: new string('b', 255)
                    )
                )
                .IsValid
        );
    }

    [Fact]
    public void BaseConfigurationValidatorErrors_AreIncluded()
    {
        InlineValidator<DataTargetConfiguration> baseValidator = new();
        baseValidator.RuleFor(x => x).Must(_ => false).WithMessage("base failed");

        ValidationResult result = new RabbitMqDataTargetConfigurationValidator(
            baseValidator
        ).Validate(Builders.RabbitMqConfiguration());

        Assert.Contains(result.Errors, e => e.ErrorMessage == "base failed");
    }
}

public class RabbitMqDataTargetValidatorTests
{
    private static RabbitMqDataTargetValidator CreateValidator(
        IValidator<DataTarget>? dataTargetValidator = null
    ) =>
        new(
            dataTargetValidator ?? new InlineValidator<DataTarget>(),
            new RabbitMqDataTargetConfigurationValidator(
                new InlineValidator<DataTargetConfiguration>()
            )
        );

    [Fact]
    public void ValidTarget_IsValid()
    {
        Assert.True(CreateValidator().Validate(Builders.RabbitMqTarget()).IsValid);
    }

    [Fact]
    public void InvalidConfiguration_ReportsError()
    {
        RabbitMqDataTarget target = RabbitMqDataTarget.Create(
            "Plant Broker",
            Builders.RabbitMqConfiguration(routingKey: string.Empty)
        );

        ValidationResult result = CreateValidator().Validate(target);

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Routing key must not be empty.");
    }

    [Fact]
    public void DataTargetValidatorErrors_AreIncluded()
    {
        InlineValidator<DataTarget> baseValidator = new();
        baseValidator.RuleFor(x => x).Must(_ => false).WithMessage("base failed");

        ValidationResult result = CreateValidator(baseValidator).Validate(Builders.RabbitMqTarget());

        Assert.Contains(result.Errors, e => e.ErrorMessage == "base failed");
    }
}

public class RabbitMqDataTargetValidatorIntegrationTests
{
    private static IValidator<RabbitMqDataTarget> ResolveValidator(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IValidator<RabbitMqDataTarget>>();

    private static ServiceProvider BuildProvider() =>
        new ServiceCollection().AddBase().AddDomainServices().BuildServiceProvider();

    [Fact]
    public void AddDomainServices_ResolvesValidator_AndValidTargetIsValid()
    {
        using ServiceProvider provider = BuildProvider();
        using IServiceScope scope = provider.CreateScope();

        ValidationResult result = ResolveValidator(scope).Validate(Builders.RabbitMqTarget());

        Assert.True(result.IsValid, string.Join(", ", result.Errors));
    }

    [Fact]
    public void ResolvedValidator_RunsNameAndConfigurationRules()
    {
        using ServiceProvider provider = BuildProvider();
        using IServiceScope scope = provider.CreateScope();

        RabbitMqDataTarget target = RabbitMqDataTarget.Create(
            "ab",
            Builders.RabbitMqConfiguration(url: "mqtt://broker.local")
        );

        ValidationResult result = ResolveValidator(scope).Validate(target);

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Data target name must be at least 3 characters long."
        );
        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Broker URL must use the 'amqp' or 'amqps' scheme."
        );
    }
}

public class RabbitMqDataTargetConfigurationRoutingKeyTemplateTests
{
    private readonly RabbitMqDataTargetConfigurationValidator _validator = new(
        new InlineValidator<DataTargetConfiguration>()
    );

    [Fact]
    public void KnownPlaceholders_AreValid()
    {
        Assert.True(
            _validator
                .Validate(Builders.RabbitMqConfiguration(routingKey: "line1.{sourceId}.{variableId}"))
                .IsValid
        );
    }

    [Fact]
    public void UnknownPlaceholder_ReportsError()
    {
        ValidationResult result = _validator.Validate(
            Builders.RabbitMqConfiguration(routingKey: "line1.{machine}")
        );

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage.StartsWith("Routing key contains unknown placeholder(s) {machine}.")
        );
    }

    [Theory]
    [InlineData("line1.{variable_id}")]
    [InlineData("line1.{ path }")]
    [InlineData("line1.{sourceId")]
    public void MalformedPlaceholder_ReportsError(string routingKey)
    {
        ValidationResult result = _validator.Validate(
            Builders.RabbitMqConfiguration(routingKey: routingKey)
        );

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage.StartsWith("Routing key contains '{' or '}' that is not part of a placeholder.")
        );
    }
}
