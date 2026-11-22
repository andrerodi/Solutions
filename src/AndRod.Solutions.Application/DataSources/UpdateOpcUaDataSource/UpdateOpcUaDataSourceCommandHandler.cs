using AndRod.Solutions.Application.DataSources.CreateOpcUaDataSource;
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

namespace AndRod.Solutions.Application.DataSources.UpdateOpcUaDataSource;

internal sealed class UpdateOpcUaDataSourceCommandHandler(
    IAppDbContext db,
    IValidator<OpcUaDataSource> validator
) : ICommandHandler<UpdateOpcUaDataSourceCommand, Result>
{
    public async ValueTask<Result> Handle(
        UpdateOpcUaDataSourceCommand command,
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

        string name = command.Name.Trim();

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(CreateOpcUaDataSourceCommandHandler.NameConflictMessage(name));
        }

        Result<(string UserName, Secret Password)> login = OpcUaLogin.Resolve(
            command.UserName,
            command.NewPassword,
            source.Configuration.Password
        );

        if (!login.IsSuccess)
        {
            return Result.Invalid(login.ValidationErrors);
        }

        OpcUaLogin.TryParseEndpoint(command.EndpointUrl, out Uri endpoint);
        db.ExpectVersion(source, command.Version);
        source.Rename(name);
        source.Reconfigure(endpoint, command.SecurityPolicy.Trim(), login.Value.UserName, login.Value.Password);

        ValidationResult validation = await validator.ValidateAsync(source, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        return await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(name, ct),
            CreateOpcUaDataSourceCommandHandler.NameConflictMessage(name),
            cancellationToken
        );

        Task<bool> NameTakenAsync(string candidate, CancellationToken ct) =>
            db.DataSources.AnyAsync(s => s.Name == candidate && s.Id != command.Id, ct);
    }
}
