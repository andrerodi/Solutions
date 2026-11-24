using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.AddDataSourceVariables;

/// <summary>
/// Adds variables to an OPC UA data source. Paths it already has are skipped. S7comm-Plus data sources use
/// <see cref="AddS7PlusDataSourceVariables.AddS7PlusDataSourceVariablesCommand"/>, which checks the poll budget too.
/// </summary>
/// <param name="Variables">The variables to add.</param>
/// <returns>How many variables were added.</returns>
public sealed record AddDataSourceVariablesCommand(
    DataSourceId Id,
    IReadOnlyCollection<NewDataSourceVariable> Variables
) : ICommand<Result<int>>;

/// <summary>
/// A variable to add, see <see cref="AddDataSourceVariablesCommand"/> and
/// <see cref="AddS7PlusDataSourceVariables.AddS7PlusDataSourceVariablesCommand"/>.
/// </summary>
/// <param name="Path">
/// What to read: for OPC UA the node id, e.g. <c>ns=3;s="DB1"."Motor"</c>; for S7comm-Plus the symbol path, e.g.
/// <c>dbD_Recipe.Recipe.Steps[0]</c>.
/// </param>
/// <param name="Name">
/// A human readable name, e.g. the node's display name <c>Motor</c>; <c>null</c> to derive it from
/// <paramref name="Path"/>, see <see cref="Domain.DataSources.OpcUa.OpcUaDataSourceVariable.NameOf"/> and
/// <see cref="Domain.DataSources.S7Plus.S7PlusDataSourceVariable.NameOf"/>.
/// </param>
public sealed record NewDataSourceVariable(string Path, string? Name = null);

internal sealed class AddDataSourceVariablesCommandValidator : AbstractValidator<AddDataSourceVariablesCommand>
{
    public AddDataSourceVariablesCommandValidator()
    {
        RuleFor(x => x.Variables).NotEmpty().WithMessage("Select at least one variable.");
        RuleForEach(x => x.Variables)
            .Must(v => v is not null && !string.IsNullOrWhiteSpace(v.Path))
            .WithMessage("A variable path must not be empty.");
    }
}
