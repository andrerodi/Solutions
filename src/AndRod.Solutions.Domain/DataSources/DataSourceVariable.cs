using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.DataSources;

/// <summary>Identity of a <see cref="DataSourceVariable"/> within its <see cref="DataSource"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct DataSourceVariableId : IStronglyTypedId<DataSourceVariableId, Guid>
{
    public static DataSourceVariableId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<DataSourceVariableId>();
    }
}

public interface IDataSourceVariable
{
    /// <summary>
    /// The path of the variable endpoint, which is used to identify the endpoint in the system.
    /// </summary>
    public string Path { get; }
}

public abstract class DataSourceVariable : Entity<DataSourceVariableId>, IDataSourceVariable
{
    public string Path { get; private set; }

#pragma warning disable CS8618 // EF Core sets Path during rehydration.
    protected DataSourceVariable() { } // EF
#pragma warning restore CS8618

    protected DataSourceVariable(string path)
        : base(DataSourceVariableId.New())
    {
        ArgumentNullException.ThrowIfNull(path);
        Path = path;
    }
}

internal sealed class DataSourceVariableValidator : AbstractValidator<DataSourceVariable>
{
    public static readonly DataSourceVariableValidator Instance = new();

    public DataSourceVariableValidator()
    {
        RuleFor(x => x.Path)
            .NotEmpty()
            .WithMessage("Path is required.")
            .MinimumLength(3)
            .WithMessage("Path must be at least 3 characters long.")
            .MaximumLength(200)
            .WithMessage("Path must not exceed 200 characters.");
    }
}