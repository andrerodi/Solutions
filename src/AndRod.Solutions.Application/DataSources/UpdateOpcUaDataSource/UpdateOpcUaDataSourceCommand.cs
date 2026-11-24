using AndRod.Solutions.Application.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.UpdateOpcUaDataSource;

/// <summary>Changes the name, server and login of an OPC UA data source. Its variables stay.</summary>
/// <param name="Version">The version the edit is based on, see <c>OpcUaDataSourceDetails.Version</c>.</param>
/// <param name="UserName">The user to log in as; empty for anonymous access.</param>
/// <param name="NewPassword">A new password; empty keeps the stored one.</param>
public sealed record UpdateOpcUaDataSourceCommand(
    DataSourceId Id,
    long Version,
    string Name,
    string EndpointUrl,
    string SecurityPolicy,
    string? UserName,
    string? NewPassword
) : ICommand<Result>
{
    // The password must not end up in logs.
    public override string ToString() =>
        $"{nameof(UpdateOpcUaDataSourceCommand)} {{ Id = {Id}, Version = {Version}, Name = {Name}, EndpointUrl = {EndpointUrl}, SecurityPolicy = {SecurityPolicy}, UserName = {UserName} }}";
}

internal sealed class UpdateOpcUaDataSourceCommandValidator : AbstractValidator<UpdateOpcUaDataSourceCommand>
{
    public UpdateOpcUaDataSourceCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.EndpointUrl).MustBeOpcTcpUrl();
        RuleFor(x => x.SecurityPolicy).NotEmpty().WithMessage("Security policy is required.");
    }
}
