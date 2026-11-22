using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.DataTargets;

[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct DataTargetId : IStronglyTypedId<DataTargetId, Guid>
{
    public static DataTargetId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<DataTargetId>();
    }
}

public abstract class DataTarget : AggregateRoot<DataTargetId>
{
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    protected DataTarget() { } // EF
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    protected DataTarget(string name, DataTargetConfiguration configuration)
        : base(DataTargetId.New())
    {
        ArgumentNullException.ThrowIfNull(name, nameof(name));
        ArgumentNullException.ThrowIfNull(configuration, nameof(configuration));

        Name = name;
        Configuration = configuration;
    }

    /// <summary>
    /// The unique name of the data target.
    /// This name is used to identify the target of variable endpoints and should be unique across all data targets.
    /// </summary>
    public string Name { get; protected set; } = string.Empty;

    public DataTargetConfiguration Configuration { get; protected set; }

    /// <summary>Gives the data target a new name. Uniqueness is checked by the application layer.</summary>
    public void Rename(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        Name = name;
    }
}

internal sealed class DataTargetValidator : AbstractValidator<DataTarget>
{
    public DataTargetValidator(IValidator<IEntity> entityValidator)
    {
        Include(entityValidator);

        RuleFor(x => x.Name)
            .NotEmpty()
            .WithMessage("Data target name must not be empty.")
            .MinimumLength(3)
            .WithMessage("Data target name must be at least 3 characters long.")
            .MaximumLength(100)
            .WithMessage("Data target name must not exceed 100 characters.");
    }
}
