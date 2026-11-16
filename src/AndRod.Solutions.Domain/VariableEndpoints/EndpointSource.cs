using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.VariableEndpoints;

/// <summary>Identity of the <see cref="EndpointSource"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct EndpointSourceId : IStronglyTypedId<EndpointSourceId, Guid>
{
    public static EndpointSourceId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<EndpointSourceId>();
    }
}

public abstract class EndpointSource : AggregateRoot<EndpointSourceId>
{
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    protected EndpointSource() { }
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    protected EndpointSource(string name, EndpointSourceConfiguration configuration)
        : base(EndpointSourceId.New())
    {
        ArgumentNullException.ThrowIfNull(name, nameof(name));
        ArgumentNullException.ThrowIfNull(configuration, nameof(configuration));

        Name = name;
        Configuration = configuration;
    }

    /// <summary>
    /// The unique name of the endpoint source. This name is used to identify the source of variable endpoints and should be unique across all endpoint sources.
    /// </summary>
    public string Name { get; protected set; } = string.Empty;

    /// <summary>
    /// The configuration associated with this endpoint source. This configuration contains settings and parameters that define how the endpoint source behaves and interacts with variable endpoints.
    /// </summary>
    public EndpointSourceConfiguration Configuration { get; protected set; }

    // TODO: We need to push the variable endpoint events to the event bus so that they can be processed by the variable endpoint service.

    private readonly HashSet<VariableEndpoint> _variableEndpoints = [];

    /// <summary>
    /// Gets the collection of variable endpoints associated with this endpoint source.
    /// </summary>
    public IReadOnlyCollection<VariableEndpoint> VariableEndpoints =>
        _variableEndpoints.AsReadOnly();

    protected void AddVariableEndpoint(VariableEndpoint variableEndpoint)
    {
        ArgumentNullException.ThrowIfNull(variableEndpoint, nameof(variableEndpoint));

        if (_variableEndpoints.Add(variableEndpoint))
        {
            // Raise an event or perform additional actions if needed
        }
    }
}

/// <summary>
/// Validator for the EndpointSource class, ensuring that its properties meet the defined validation rules.
/// </summary>
internal sealed class EndpointSourceValidator : AbstractValidator<EndpointSource>
{
    public EndpointSourceValidator(IValidator<IAggregateRoot> aggregateRootValidator)
    {
        // Use base validator for aggregate root validation
        Include(aggregateRootValidator);

        RuleFor(x => x.Name)
            .NotEmpty()
            .WithMessage("Name is required.")
            .MinimumLength(3)
            .WithMessage("Name must be at least 3 characters long.")
            .MaximumLength(100)
            .WithMessage("Name must not exceed 100 characters.")
            // Only allow alphanumeric characters, spaces, hyphens, and underscores
            .Matches("^[a-zA-Z0-9 _-]+$")
            .WithMessage(
                "Name can only contain alphanumeric characters, spaces, hyphens, and underscores."
            )
            // Maximum of 1 consecutive space, hyphen, or underscore
            .Matches("^(?!.*[ _-]{2,}).*$")
            .WithMessage(
                "Name must not contain more than one consecutive space, hyphen, or underscore."
            )
            // Cannot start or end with a space, hyphen, or underscore
            .Matches("^(?![ _-])(.*?)(?<![ _-])$")
            .WithMessage("Name must not start or end with a space, hyphen, or underscore.");

        RuleFor(x => x.VariableEndpoints)
            .NotNull()
            .WithMessage("Variable endpoints collection must not be null.")
            .ForEach(variableEndpoint =>
                variableEndpoint.SetValidator(VariableEndpointValidator.Instance)
            );

        RuleFor(x => x.VariableEndpoints)
            // Variable endpoints must not be null
            .Must(variableEndpoints => variableEndpoints.All(ve => ve != null))
            .WithMessage("Variable endpoints must not contain null values.")
            // Variable endpoints should not be equal
            .Must(variableEndpoints =>
                variableEndpoints.Select(v => v.Path).Distinct().Count() == variableEndpoints.Count
            )
            .WithMessage(
                (_, ve) =>
                    $"Variable endpoints must not contain duplicate values. Duplicate values: {string.Join(", ", ve.GroupBy(v => v).Where(g => g.Count() > 1).Select(g => g.Key.Path))}"
            );

        RuleFor(x => x.Configuration).NotNull().WithMessage("Configuration must not be null.");
    }
}
