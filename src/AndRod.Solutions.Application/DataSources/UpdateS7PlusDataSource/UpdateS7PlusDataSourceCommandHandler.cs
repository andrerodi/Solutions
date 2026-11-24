using AndRod.Solutions.Application.DataSources.CreateOpcUaDataSource;
using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.UpdateS7PlusDataSource;

internal sealed class UpdateS7PlusDataSourceCommandHandler(
    IAppDbContext db,
    IValidator<S7PlusDataSource> validator,
    IS7PlusPollBudgetCheck budgetCheck
) : ICommandHandler<UpdateS7PlusDataSourceCommand, Result<PollBudgetCheck>>
{
    public async ValueTask<Result<PollBudgetCheck>> Handle(
        UpdateS7PlusDataSourceCommand command,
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

        string name = command.Name.Trim();
        string nameConflict = CreateOpcUaDataSourceCommandHandler.NameConflictMessage(name);

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(nameConflict);
        }

        S7PlusDataSourceConfiguration configuration = source.Configuration;
        Result<(string UserName, Secret Password)> login = S7PlusLogin.Resolve(
            command.UserName,
            command.NewPassword,
            command.ClearPassword ? Secret.Empty : configuration.Password
        );

        if (!login.IsSuccess)
        {
            return Result.Invalid(login.ValidationErrors);
        }

        string host = command.Host.Trim();
        // Only these change what is read from which PLC, or how fast it must be; a rename does not.
        bool affectsPolling =
            host != configuration.Host
            || command.SecurityMode != configuration.SecurityMode
            || login.Value.UserName != configuration.UserName
            || login.Value.Password.Value != configuration.Password.Value
            || command.PollInterval != configuration.PollInterval
            || command.MaxPollInterval != configuration.MaxPollInterval;

        db.ExpectVersion(source, command.Version);
        source.Rename(name);
        source.Reconfigure(
            host,
            command.SecurityMode,
            login.Value.UserName,
            login.Value.Password,
            command.PollInterval,
            command.MaxPollInterval
        );

        ValidationResult validation = await validator.ValidateAsync(source, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        PollBudgetCheck check = PollBudgetCheck.Passed;

        if (affectsPolling)
        {
            Result<PollBudgetCheck> budget = await budgetCheck.CheckAsync(source, cancellationToken);

            if (!budget.IsSuccess)
            {
                return budget;
            }

            check = budget.Value;
        }

        Result saved = await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(name, ct),
            nameConflict,
            cancellationToken
        );

        return saved.IsSuccess ? check : Result.Conflict([.. saved.Errors]);

        Task<bool> NameTakenAsync(string candidate, CancellationToken ct) =>
            db.DataSources.AnyAsync(s => s.Name == candidate && s.Id != command.Id, ct);
    }
}
