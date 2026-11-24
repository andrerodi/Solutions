using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using FluentValidation;
using FluentValidation.Results;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.S7Plus;

public class S7PlusDataSourceConfigurationTests
{
    private static readonly Secret Password = Secret.Create("s3cret").Value;

    private readonly S7PlusDataSourceConfigurationValidator _validator = new(
        new InlineValidator<DataSourceConfiguration>()
    );

    [Fact]
    public void Create_Default_HasSpecDefaults()
    {
        var c = S7PlusDataSourceConfiguration.Create();

        Assert.Equal("localhost", c.Host);
        Assert.Equal(TimeSpan.FromSeconds(1), c.PollInterval);
        Assert.Equal(TimeSpan.FromSeconds(2), c.MaxPollInterval);
        Assert.Equal(S7PlusSecurityMode.Auto, c.SecurityMode);
        Assert.Equal("", c.UserName);
        Assert.Same(Secret.Empty, c.Password);
        Assert.True(c.Id.IsInitialized());
    }

    [Fact]
    public void Create_SetsAllProperties()
    {
        var c = S7PlusDataSourceConfiguration.Create(
            "plc-01",
            S7PlusSecurityMode.Tls,
            "operator",
            Password,
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(5)
        );

        Assert.Equal("plc-01", c.Host);
        Assert.Equal(S7PlusSecurityMode.Tls, c.SecurityMode);
        Assert.Equal("operator", c.UserName);
        Assert.Same(Password, c.Password);
        Assert.Equal(TimeSpan.FromMilliseconds(500), c.PollInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), c.MaxPollInterval);
    }

    [Fact]
    public void Create_NullArguments_Throw()
    {
        TimeSpan t = TimeSpan.FromSeconds(1);
        Assert.Throws<ArgumentNullException>(() =>
            S7PlusDataSourceConfiguration.Create(null!, S7PlusSecurityMode.Auto, "", Password, t, t)
        );
        Assert.Throws<ArgumentNullException>(() =>
            S7PlusDataSourceConfiguration.Create("h", S7PlusSecurityMode.Auto, null!, Password, t, t)
        );
        Assert.Throws<ArgumentNullException>(() =>
            S7PlusDataSourceConfiguration.Create("h", S7PlusSecurityMode.Auto, "", null!, t, t)
        );
    }

    [Fact]
    public void Default_IsValid()
    {
        ValidationResult result = _validator.Validate(S7PlusDataSourceConfiguration.Create());

        Assert.True(result.IsValid, string.Join(", ", result.Errors));
    }

    [Theory]
    [InlineData(99, 2000, "Poll interval must be between 100 ms and 1 min.")]
    [InlineData(60_001, 120_000, "Poll interval must be between 100 ms and 1 min.")]
    [InlineData(1000, 999, "Max poll interval must not be shorter than the poll interval.")]
    [InlineData(1000, 120_001, "Max poll interval must not exceed 2 min.")]
    public void Validate_IntervalOutOfRange_ReportsError(int pollMs, int maxMs, string message)
    {
        ValidationResult result = _validator.Validate(
            S7PlusDataSourceConfiguration.Create(
                "plc-01",
                S7PlusSecurityMode.Auto,
                "",
                Secret.Empty,
                TimeSpan.FromMilliseconds(pollMs),
                TimeSpan.FromMilliseconds(maxMs)
            )
        );

        Assert.Contains(result.Errors, e => e.ErrorMessage == message);
    }

    [Fact]
    public void Validate_EmptyHost_ReportsError()
    {
        ValidationResult result = _validator.Validate(
            S7PlusDataSourceConfiguration.Create(
                "",
                S7PlusSecurityMode.Auto,
                "",
                Secret.Empty,
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(2)
            )
        );

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Host is required.");
    }

    // The "All VariableEndpoints must be of type" rule cannot be exercised: DataSource.AddVariableEndpoint is
    // protected, so a non-S7 variable cannot be put into an S7 source through the public API.
}
