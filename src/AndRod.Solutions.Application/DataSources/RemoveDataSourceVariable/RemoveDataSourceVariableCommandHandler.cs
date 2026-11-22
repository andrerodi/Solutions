using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.RemoveDataSourceVariable;

internal sealed class RemoveDataSourceVariableCommandHandler(IAppDbContext db)
    : ICommandHandler<RemoveDataSourceVariableCommand, Result>
{
    public async ValueTask<Result> Handle(
        RemoveDataSourceVariableCommand command,
        CancellationToken cancellationToken
    )
    {
        OpcUaDataSource? source = await db
            .DataSources.OfType<OpcUaDataSource>()
            .SingleOrDefaultAsync(s => s.Id == command.Id, cancellationToken);

        OpcUaDataSourceVariable? variable = source?.OpcUaVariableEndpoints.FirstOrDefault(v =>
            v.Id == command.VariableId
        );

        if (source is null || variable is null)
        {
            return Result.NotFound($"Variable '{command.VariableId}' of data source '{command.Id}' does not exist.");
        }

        source.RemoveVariableEndpoint(variable);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Conflict(SaveChangesExtensions.CHANGED_CONCURRENTLY);
        }
    }
}
