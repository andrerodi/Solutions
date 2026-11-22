using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.AddDataSourceVariables;

internal sealed class AddDataSourceVariablesCommandHandler(
    IAppDbContext db,
    IValidator<OpcUaDataSource> validator
) : ICommandHandler<AddDataSourceVariablesCommand, Result<int>>
{
    public async ValueTask<Result<int>> Handle(
        AddDataSourceVariablesCommand command,
        CancellationToken cancellationToken
    )
    {
        OpcUaDataSource? source = await db
            .DataSources.OfType<OpcUaDataSource>()
            .SingleOrDefaultAsync(s => s.Id == command.Id, cancellationToken);

        if (source is null)
        {
            return Result.NotFound($"OPC UA data source '{command.Id}' does not exist.");
        }

        int added = command.Variables.Count(variable =>
            source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(variable.Path.Trim(), variable.Name))
        );

        if (added == 0)
        {
            return 0;
        }

        ValidationResult validation = await validator.ValidateAsync(source, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Conflict(SaveChangesExtensions.CHANGED_CONCURRENTLY);
        }

        return added;
    }
}
