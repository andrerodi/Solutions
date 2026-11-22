using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Events;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.DataSources;

/// <summary>Identity of the <see cref="DataSource"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct DataSourceId : IStronglyTypedId<DataSourceId, Guid>
{
    public static DataSourceId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<DataSourceId>();
    }
}

public abstract class DataSource : AggregateRoot<DataSourceId>
{
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    protected DataSource() { }
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    protected DataSource(string name, DataSourceConfiguration configuration)
        : base(DataSourceId.New())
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
    public DataSourceConfiguration Configuration { get; protected set; }

    /// <summary>Gives the data source a new name. Uniqueness is checked by the application layer.</summary>
    public void Rename(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        Name = name;
    }

    // TODO: We need to push the variable endpoint events to the event bus so that they can be processed by the variable endpoint service.

    private readonly HashSet<DataSourceVariable> _variableEndpoints = [];

    /// <summary>
    /// Gets the collection of variable endpoints associated with this endpoint source.
    /// </summary>
    public IReadOnlyCollection<DataSourceVariable> VariableEndpoints =>
        _variableEndpoints.AsReadOnly();

    /// <summary>
    /// Adds a new <see cref="DataSourceVariable"/> to the collection of variable endpoints.
    /// Does nothing if the source already has a variable with the same <see cref="DataSourceVariable.Path"/>.
    /// </summary>
    /// <param name="variableEndpoint">The variable endpoint to add.</param>
    /// <returns><c>true</c> if it was added; <c>false</c> if its path is already present.</returns>
    protected bool AddVariableEndpoint(DataSourceVariable variableEndpoint)
    {
        ArgumentNullException.ThrowIfNull(variableEndpoint, nameof(variableEndpoint));

        // Paths are unique per source; entity equality (by id) alone would let the same path in twice.
        if (_variableEndpoints.Any(v => v.Path == variableEndpoint.Path))
        {
            return false;
        }

        _variableEndpoints.Add(variableEndpoint);
        RaiseDomainEvent(new DataSourceVariableAddedDomainEvent(Id, variableEndpoint.Id));

        return true;
    }

    /// <summary>
    /// Removes an existing <see cref="DataSourceVariable"/> from the collection of variable endpoints.
    /// </summary>
    /// <param name="variableEndpoint">The variable endpoint to remove.</param>
    /// <returns><c>true</c> if it was removed; <c>false</c> if the source did not contain it.</returns>
    protected bool RemoveVariableEndpoint(DataSourceVariable variableEndpoint)
    {
        ArgumentNullException.ThrowIfNull(variableEndpoint, nameof(variableEndpoint));

        if (!_variableEndpoints.Remove(variableEndpoint))
        {
            return false;
        }

        RaiseDomainEvent(new DataSourceVariableRemovedDomainEvent(Id, variableEndpoint.Id));

        return true;
    }
}

/// <summary>
/// Validator for the <see cref="DataSource"/> class, ensuring that its properties meet the defined validation rules.
/// </summary>
internal sealed class DataSourceValidator : AbstractValidator<DataSource>
{
    public DataSourceValidator(IValidator<IAggregateRoot> aggregateRootValidator)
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
                variableEndpoint.SetValidator(DataSourceVariableValidator.Instance)
            );

        RuleFor(x => x.VariableEndpoints)
            // Variable endpoints must not be null
            .Must(variableEndpoints => variableEndpoints.All(ve => ve != null))
            .WithMessage("Variable endpoints must not contain null values.");

        // Unique paths are enforced by AddVariableEndpoint and by a unique index in the database.

        RuleFor(x => x.Configuration).NotNull().WithMessage("Configuration must not be null.");
    }
}

/// <summary>
/// Raised when a new <see cref="DataSourceVariable"/> is added to a <see cref="DataSource"/>.
/// </summary>
internal sealed record DataSourceVariableAddedDomainEvent(
    DataSourceId SourceId,
    DataSourceVariableId VariableId
) : DomainEvent;

/// <summary>
/// Raised when a <see cref="DataSourceVariable"/> is removed from a <see cref="DataSource"/>.
/// </summary>
internal sealed record DataSourceVariableRemovedDomainEvent(
    DataSourceId SourceId,
    DataSourceVariableId VariableId
) : DomainEvent;