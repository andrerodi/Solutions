using AndRod.Solutions.Application.DataSources.OpcUa;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.CreateOpcUaDataSource;

internal sealed class CreateOpcUaDataSourceCommandHandler(IAppDbContext db, IValidator<OpcUaDataSource> validator)
    : ICommandHandler<CreateOpcUaDataSourceCommand, Result<DataSourceId>>
{
    public async ValueTask<Result<DataSourceId>> Handle(
        CreateOpcUaDataSourceCommand command,
        CancellationToken cancellationToken
    )
    {
        string name = command.Name.Trim();

        if (await NameTakenAsync(name, cancellationToken))
        {
            return NameConflict(name);
        }

        Result<(string UserName, Secret Password)> login = OpcUaLogin.Resolve(
            command.UserName,
            command.Password,
            existingPassword: null
        );

        if (!login.IsSuccess)
        {
            return Result.Invalid(login.ValidationErrors);
        }

        OpcUaLogin.TryParseEndpoint(command.EndpointUrl, out Uri endpoint);
        OpcUaDataSource source = OpcUaDataSource.Create(
            name,
            OpcUaDataSourceConfiguration.Create(
                endpoint,
                command.SecurityPolicy.Trim(),
                login.Value.UserName,
                login.Value.Password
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
            NameConflictMessage(name),
            cancellationToken
        );

        return saved.IsSuccess ? source.Id : Result.Conflict([.. saved.Errors]);
    }

    private Task<bool> NameTakenAsync(string name, CancellationToken cancellationToken) =>
        db.DataSources.AnyAsync(s => s.Name == name, cancellationToken);

    internal static string NameConflictMessage(string name) => $"A data source named '{name}' already exists.";

    private static Result<DataSourceId> NameConflict(string name) => Result.Conflict(NameConflictMessage(name));
}
