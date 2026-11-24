using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.AddS7PlusDataSourceVariables;

internal sealed class AddS7PlusDataSourceVariablesCommandHandler(
    IAppDbContext db,
    IValidator<S7PlusDataSource> validator,
    IS7PlusPollBudgetCheck budgetCheck
) : ICommandHandler<AddS7PlusDataSourceVariablesCommand, Result<AddS7PlusVariablesOutcome>>
{
    public async ValueTask<Result<AddS7PlusVariablesOutcome>> Handle(
        AddS7PlusDataSourceVariablesCommand command,
        CancellationToken cancellationToken
    )
    {
        S7PlusDataSource? source = await db
            .DataSources.OfType<S7PlusDataSource>()
            .SingleOrDefaultAsync(s => s.Id == command.Id, cancellationToken);

        if (source is null)
        {
            return Result.NotFound($"S7 data source '{command.Id}' does not exist.");
        }

        int added = command.Variables.Count(variable =>
            source.AddVariableEndpoint(S7PlusDataSourceVariable.Create(variable.Path.Trim(), variable.Name))
        );

        if (added == 0)
        {
            return new AddS7PlusVariablesOutcome(0, null);
        }

        ValidationResult validation = await validator.ValidateAsync(source, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        Result<PollBudgetCheck> budget = await budgetCheck.CheckAsync(source, cancellationToken);

        if (!budget.IsSuccess)
        {
            // Not saved; keeps the status and errors (Invalid with the reason).
            return budget.Map(_ => new AddS7PlusVariablesOutcome(0, null));
        }

        Result saved = await db.SaveAsync(cancellationToken);

        return saved.IsSuccess ? new AddS7PlusVariablesOutcome(added, budget.Value.Warning) : saved;
    }
}
