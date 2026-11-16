using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Domain.Tests.TestData;
using AndRod.Solutions.Domain.VariableEndpoints;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;
using FluentValidation;
using FluentValidation.Results;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints;

public class VariableEndpointValidatorTests
{
    [Theory]
    [InlineData("abc")]
    [InlineData(Builders.VALID_OPC_UA_PATH)]
    public void ValidPath_IsValid(string path)
    {
        Assert.True(VariableEndpointValidator.Instance.Validate(OpcUaVariableEndpoint.Create(path)).IsValid);
    }

    [Theory]
    [InlineData("", "Path is required.")]
    [InlineData("ab", "Path must be at least 3 characters long.")]
    public void InvalidPath_ReportsError(string path, string expectedMessage)
    {
        ValidationResult result = VariableEndpointValidator.Instance.Validate(OpcUaVariableEndpoint.Create(path));

        Assert.Contains(result.Errors, e => e.ErrorMessage == expectedMessage);
    }

    [Fact]
    public void TooLongPath_ReportsError()
    {
        ValidationResult result = VariableEndpointValidator.Instance.Validate(
            OpcUaVariableEndpoint.Create(new string('a', 201))
        );

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Path must not exceed 200 characters.");
    }
}

public class OpcUaVariableEndpointValidatorTests
{
    private readonly OpcUaVariableEndpointValidator _validator = new(VariableEndpointValidator.Instance);

    [Theory]
    [InlineData(Builders.VALID_OPC_UA_PATH)]
    [InlineData("opc.ua://server/node")]
    public void ValidOpcUaPath_IsValid(string path)
    {
        Assert.True(_validator.Validate(OpcUaVariableEndpoint.Create(path)).IsValid);
    }

    [Theory]
    [InlineData("http://server/node")]
    [InlineData("opc.ua://server")]
    [InlineData("opc.ua://ser ver/node")]
    [InlineData("opc.ua://server:port/node")]
    public void InvalidOpcUaPath_IsInvalid(string path)
    {
        ValidationResult result = _validator.Validate(OpcUaVariableEndpoint.Create(path));

        Assert.Contains(result.Errors, e => e.ErrorMessage == "The path must be a valid OPC UA variable endpoint path.");
    }
}

public class EndpointSourceValidatorTests
{
    private readonly EndpointSourceValidator _validator = new(new InlineValidator<IAggregateRoot>());

    [Theory]
    [InlineData("Line 1")]
    [InlineData("plc_01-north")]
    [InlineData("abc")]
    public void ValidName_IsValid(string name)
    {
        Assert.True(_validator.Validate(Builders.OpcUaSource(name)).IsValid);
    }

    [Theory]
    [InlineData("", "Name is required.")]
    [InlineData("ab", "Name must be at least 3 characters long.")]
    [InlineData("Line#1", "Name can only contain alphanumeric characters, spaces, hyphens, and underscores.")]
    [InlineData("Line  1", "Name must not contain more than one consecutive space, hyphen, or underscore.")]
    [InlineData("Line-_1", "Name must not contain more than one consecutive space, hyphen, or underscore.")]
    [InlineData(" Line1", "Name must not start or end with a space, hyphen, or underscore.")]
    [InlineData("Line1_", "Name must not start or end with a space, hyphen, or underscore.")]
    public void InvalidName_ReportsError(string name, string expectedMessage)
    {
        ValidationResult result = _validator.Validate(Builders.OpcUaSource(name));

        Assert.Contains(result.Errors, e => e.ErrorMessage == expectedMessage);
    }

    [Fact]
    public void TooLongName_ReportsError()
    {
        ValidationResult result = _validator.Validate(Builders.OpcUaSource(new string('a', 101)));

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Name must not exceed 100 characters.");
    }

    [Fact]
    public void DuplicateVariableEndpointPaths_ReportsError()
    {
        OpcUaEndpointSource source = Builders.OpcUaSource();
        source.AddVariableEndpoint(OpcUaVariableEndpoint.Create(Builders.VALID_OPC_UA_PATH));
        source.AddVariableEndpoint(OpcUaVariableEndpoint.Create(Builders.VALID_OPC_UA_PATH));

        ValidationResult result = _validator.Validate(source);

        Assert.Contains(result.Errors, e => e.ErrorMessage.StartsWith("Variable endpoints must not contain duplicate values."));
    }

    [Fact]
    public void InvalidVariableEndpoint_ReportsError()
    {
        OpcUaEndpointSource source = Builders.OpcUaSource();
        source.AddVariableEndpoint(OpcUaVariableEndpoint.Create("ab"));

        ValidationResult result = _validator.Validate(source);

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Path must be at least 3 characters long.");
    }

    [Fact]
    public void AggregateRootValidatorErrors_AreIncluded()
    {
        InlineValidator<IAggregateRoot> aggregateRootValidator = new();
        aggregateRootValidator.RuleFor(x => x).Must(_ => false).WithMessage("root failed");

        ValidationResult result = new EndpointSourceValidator(aggregateRootValidator).Validate(Builders.OpcUaSource());

        Assert.Contains(result.Errors, e => e.ErrorMessage == "root failed");
    }
}

public class OpcUaEndpointSourceConfigurationValidatorTests
{
    private readonly OpcUaEndpointSourceConfigurationValidator _validator = new(new InlineValidator<EndpointSourceConfiguration>());

    [Fact]
    public void RelativeEndpointUrl_ReportsError()
    {
        ValidationResult result = _validator.Validate(Builders.OpcUaConfiguration("relative/path"));

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Endpoint URL must be an absolute URI.");
    }

    [Fact]
    public void ConfigurationFromCreate_RequiresSecurityPolicyAndUserName()
    {
        // Create() currently leaves SecurityPolicy and UserName empty, which the validator rejects.
        ValidationResult result = _validator.Validate(Builders.OpcUaConfiguration());

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Security policy is required.");
        Assert.Contains(result.Errors, e => e.ErrorMessage == "User name is required.");
        Assert.DoesNotContain(result.Errors, e => e.ErrorMessage == "Endpoint URL must be an absolute URI.");
    }
}
