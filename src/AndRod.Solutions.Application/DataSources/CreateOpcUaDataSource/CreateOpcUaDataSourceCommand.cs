using AndRod.Solutions.Application.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.CreateOpcUaDataSource;

/// <summary>Creates an OPC UA data source without variables.</summary>
/// <param name="EndpointUrl">The server, e.g. <c>opc.tcp://plc:4840</c>.</param>
/// <param name="SecurityPolicy">E.g. <c>None</c> or <c>Basic256Sha256</c>.</param>
/// <param name="UserName">The user to log in as; empty for anonymous access.</param>
/// <param name="Password">The password; required with a user name.</param>
/// <returns>The id of the new data source.</returns>
public sealed record CreateOpcUaDataSourceCommand(
    string Name,
    string EndpointUrl,
    string SecurityPolicy,
    string? UserName,
    string? Password
) : ICommand<Result<DataSourceId>>
{
    // The password must not end up in logs.
    public override string ToString() =>
        $"{nameof(CreateOpcUaDataSourceCommand)} {{ Name = {Name}, EndpointUrl = {EndpointUrl}, SecurityPolicy = {SecurityPolicy}, UserName = {UserName} }}";
}

internal sealed class CreateOpcUaDataSourceCommandValidator : AbstractValidator<CreateOpcUaDataSourceCommand>
{
    public CreateOpcUaDataSourceCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.EndpointUrl).MustBeOpcTcpUrl();
        RuleFor(x => x.SecurityPolicy).NotEmpty().WithMessage("Security policy is required.");
    }
}
