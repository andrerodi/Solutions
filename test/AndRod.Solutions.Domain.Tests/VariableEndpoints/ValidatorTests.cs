using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.Tests.TestData;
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
        Assert.True(
            DataSourceVariableValidator
                .Instance.Validate(OpcUaDataSourceVariable.Create(path))
                .IsValid
        );
    }

    [Theory]
    [InlineData("", "Path is required.")]
    [InlineData("ab", "Path must be at least 3 characters long.")]
    public void InvalidPath_ReportsError(string path, string expectedMessage)
    {
        ValidationResult result = DataSourceVariableValidator.Instance.Validate(
            OpcUaDataSourceVariable.Create(path)
        );

        Assert.Contains(result.Errors, e => e.ErrorMessage == expectedMessage);
    }

    [Fact]
    public void TooLongPath_ReportsError()
    {
        ValidationResult result = DataSourceVariableValidator.Instance.Validate(
            OpcUaDataSourceVariable.Create(new string('a', 201))
        );

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Path must not exceed 200 characters."
        );
    }
}

public class OpcUaVariableEndpointValidatorTests
{
    private readonly OpcUaDataSourceVariableValidator _validator = new(
        DataSourceVariableValidator.Instance
    );

    [Theory]
    [InlineData(Builders.VALID_OPC_UA_PATH)]
    [InlineData("ns=0;i=2258")]
    [InlineData("i=2258")]
    [InlineData("ns=2;s=Machine1.Temperature")]
    [InlineData("ns=2;s=Machine1.Motor.Speed")]
    [InlineData("ns=2;s=Tank01.Level")]
    [InlineData("ns=2;s=Machine1.Running")]
    [InlineData("ns=3;s=Folder/Item;with;semicolons")]
    [InlineData("ns=65535;i=4294967295")]
    [InlineData("ns=1;g=09087e75-8e5e-499b-954f-f2a9603db28a")]
    [InlineData("ns=1;b=M/RbKBsRVkePCePcx24oRA==")]
    [InlineData("nsu=http://widgets.com/schemas/hello;s=Hello World")]
    public void ValidOpcUaPath_IsValid(string path)
    {
        Assert.True(_validator.Validate(OpcUaDataSourceVariable.Create(path)).IsValid);
    }

    [Theory]
    [InlineData("opc.ua://plc-01.local:4840/ns2/Line1/Temperature")]
    [InlineData("Machine1.Temperature")]
    [InlineData("ns=2;s=")]
    [InlineData("ns=2;x=Foo")]
    [InlineData("ns=2;i=abc")]
    [InlineData("ns=2;i=4294967296")]
    [InlineData("ns=65536;i=1")]
    [InlineData("ns=02;i=1")]
    [InlineData("ns=-1;i=1")]
    [InlineData("NS=2;s=Foo")]
    [InlineData("ns=2s=Foo")]
    [InlineData("ns=1;g=09087e75-8e5e-499b-954f")]
    [InlineData("ns=1;b=abc")]
    [InlineData("nsu=;s=Foo")]
    public void InvalidOpcUaPath_IsInvalid(string path)
    {
        ValidationResult result = _validator.Validate(OpcUaDataSourceVariable.Create(path));

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "The path must be a valid OPC UA variable endpoint path."
        );
    }
}

public class EndpointSourceValidatorTests
{
    private readonly DataSourceValidator _validator = new(new InlineValidator<IAggregateRoot>());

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
    [InlineData(
        "Line#1",
        "Name can only contain alphanumeric characters, spaces, hyphens, and underscores."
    )]
    [InlineData(
        "Line  1",
        "Name must not contain more than one consecutive space, hyphen, or underscore."
    )]
    [InlineData(
        "Line-_1",
        "Name must not contain more than one consecutive space, hyphen, or underscore."
    )]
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

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Name must not exceed 100 characters."
        );
    }

    [Fact]
    public void InvalidVariableEndpoint_ReportsError()
    {
        OpcUaDataSource source = Builders.OpcUaSource();
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create("ab"));

        ValidationResult result = _validator.Validate(source);

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Path must be at least 3 characters long."
        );
    }

    [Fact]
    public void AggregateRootValidatorErrors_AreIncluded()
    {
        InlineValidator<IAggregateRoot> aggregateRootValidator = new();
        aggregateRootValidator.RuleFor(x => x).Must(_ => false).WithMessage("root failed");

        ValidationResult result = new DataSourceValidator(aggregateRootValidator).Validate(
            Builders.OpcUaSource()
        );

        Assert.Contains(result.Errors, e => e.ErrorMessage == "root failed");
    }
}

public class OpcUaEndpointSourceConfigurationValidatorTests
{
    private readonly OpcUaEndpointSourceConfigurationValidator _validator = new(
        new InlineValidator<DataSourceConfiguration>()
    );

    [Fact]
    public void EmptyPassword_IsAllowed()
    {
        // Create() (default configuration) uses Secret.Empty for anonymous access.
        OpcUaDataSourceConfiguration configuration = OpcUaDataSourceConfiguration.Create();

        ValidationResult result = _validator.Validate(configuration);

        Assert.Same(Secret.Empty, configuration.Password);
        Assert.True(result.IsValid, string.Join(", ", result.Errors));
    }

    [Fact]
    public void RelativeEndpointUrl_ReportsError()
    {
        ValidationResult result = _validator.Validate(Builders.OpcUaConfiguration("relative/path"));

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Endpoint URL must be an absolute URI."
        );
    }

    [Fact]
    public void ConfigurationWithCredentials_IsValid()
    {
        ValidationResult result = _validator.Validate(Builders.OpcUaConfiguration());

        Assert.True(result.IsValid, string.Join(", ", result.Errors));
    }

    [Fact]
    public void EmptySecurityPolicyAndUserName_ReportErrors()
    {
        ValidationResult result = _validator.Validate(
            OpcUaDataSourceConfiguration.Create(
                new Uri("opc.tcp://plc-01.local:4840"),
                string.Empty,
                string.Empty,
                Secret.Empty
            )
        );

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Security policy is required.");
        Assert.Contains(result.Errors, e => e.ErrorMessage == "User name is required.");
    }
}

public class OpcUaEndpointSourceValidatorTests
{
    private readonly OpcUaDataSourceValidator _validator = new(
        new DataSourceValidator(new InlineValidator<IAggregateRoot>()),
        new OpcUaEndpointSourceConfigurationValidator(new InlineValidator<DataSourceConfiguration>())
    );

    [Fact]
    public void InvalidVariable_ReportsEachErrorOnce()
    {
        OpcUaDataSource source = Builders.OpcUaSource();
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create("ab"));

        ValidationResult result = _validator.Validate(source);

        Assert.Single(result.Errors, e => e.ErrorMessage == "Path must be at least 3 characters long.");
        Assert.Single(
            result.Errors,
            e => e.ErrorMessage == "The path must be a valid OPC UA variable endpoint path."
        );
    }
}
