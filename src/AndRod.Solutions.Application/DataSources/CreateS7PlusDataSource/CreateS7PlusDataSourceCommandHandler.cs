using AndRod.Solutions.Application.DataSources.CreateOpcUaDataSource;
using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.CreateS7PlusDataSource;

internal sealed class CreateS7PlusDataSourceCommandHandler(IAppDbContext db, IValidator<S7PlusDataSource> validator)
    : ICommandHandler<CreateS7PlusDataSourceCommand, Result<DataSourceId>>
{
    public async ValueTask<Result<DataSourceId>> Handle(
        CreateS7PlusDataSourceCommand command,
        CancellationToken cancellationToken
    )
    {
        string name = command.Name.Trim();
        string nameConflict = CreateOpcUaDataSourceCommandHandler.NameConflictMessage(name);

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(nameConflict);
        }

        Result<(string UserName, Secret Password)> login = S7PlusLogin.Resolve(
            command.UserName,
            command.Password,
            existingPassword: null
        );

        if (!login.IsSuccess)
        {
            return Result.Invalid(login.ValidationErrors);
        }

        // No variables yet, so nothing to check against the PLC's poll budget.
        S7PlusDataSource source = S7PlusDataSource.Create(
            name,
            S7PlusDataSourceConfiguration.Create(
                command.Host.Trim(),
                command.SecurityMode,
                login.Value.UserName,
                login.Value.Password,
                command.PollInterval,
                command.MaxPollInterval
            )
        );

        ValidationResult validation = await validator.ValidateAsync(source, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        db.DataSources.Add(source);
        Result saved = await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(name, ct),
            nameConflict,
            cancellationToken
        );

        return saved.IsSuccess ? source.Id : Result.Conflict([.. saved.Errors]);
    }

    private Task<bool> NameTakenAsync(string name, CancellationToken cancellationToken) =>
        db.DataSources.AnyAsync(s => s.Name == name, cancellationToken);
}
