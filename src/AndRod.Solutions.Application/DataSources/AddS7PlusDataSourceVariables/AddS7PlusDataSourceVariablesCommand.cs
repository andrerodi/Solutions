using AndRod.Solutions.Application.DataSources.AddDataSourceVariables;
using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.AddS7PlusDataSourceVariables;

/// <summary>
/// Adds variables to an S7comm-Plus data source. Paths it already has are skipped. Before saving, the poll budget is
/// checked with the new variables (see <see cref="IS7PlusPollBudgetCheck"/>).
/// </summary>
/// <param name="Variables">
/// The variables to add; a path is a symbol path such as <c>dbD_Recipe.Recipe.Steps[0]</c>, and may name a leaf, a
/// structure, an array or a whole DB. Without a name, the last path segment is used.
/// </param>
/// <returns>
/// How many variables were added, with a warning to show if the poll budget could not be checked;
/// <see cref="ResultStatus.Invalid"/> (nothing saved) if a data source's max poll interval would break.
/// </returns>
public sealed record AddS7PlusDataSourceVariablesCommand(
    DataSourceId Id,
    IReadOnlyCollection<NewDataSourceVariable> Variables
) : ICommand<Result<AddS7PlusVariablesOutcome>>;

/// <summary>The outcome of <see cref="AddS7PlusDataSourceVariablesCommand"/>.</summary>
/// <param name="Added">How many variables were added.</param>
/// <param name="Warning">Why the poll budget was not checked, to show to the user; <c>null</c> if it was.</param>
public sealed record AddS7PlusVariablesOutcome(int Added, string? Warning);

internal sealed class AddS7PlusDataSourceVariablesCommandValidator
    : AbstractValidator<AddS7PlusDataSourceVariablesCommand>
{
    public AddS7PlusDataSourceVariablesCommandValidator()
    {
        RuleFor(x => x.Variables).NotEmpty().WithMessage("Select at least one variable.");
        RuleForEach(x => x.Variables)
            .Must(v => v is not null && !string.IsNullOrWhiteSpace(v.Path))
            .WithMessage("A variable path must not be empty.");
    }
}
