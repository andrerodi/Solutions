using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.S7Plus.CreateS7PlusDataSource;

/// <summary>Creates an S7comm-Plus (Siemens S7-1200/1500) data source without variables.</summary>
/// <param name="Host">The PLC's host name or IP address, e.g. <c>192.168.0.10</c>.</param>
/// <param name="UserName">The user to log in as, for PLCs with user management; empty for none.</param>
/// <param name="Password">The PLC's access-level password; empty for none.</param>
/// <param name="PollInterval">How often the variables are read, 100 ms to 1 min.</param>
/// <param name="MaxPollInterval">The longest time a value may go without being read, up to 2 min.</param>
/// <returns>The id of the new data source.</returns>
public sealed record CreateS7PlusDataSourceCommand(
    string Name,
    string Host,
    S7PlusSecurityMode SecurityMode,
    string? UserName,
    string? Password,
    TimeSpan PollInterval,
    TimeSpan MaxPollInterval
) : ICommand<Result<DataSourceId>>
{
    // The password must not end up in logs.
    public override string ToString() =>
        $"{nameof(CreateS7PlusDataSourceCommand)} {{ Name = {Name}, Host = {Host}, SecurityMode = {SecurityMode}, UserName = {UserName}, PollInterval = {PollInterval}, MaxPollInterval = {MaxPollInterval} }}";
}

internal sealed class CreateS7PlusDataSourceCommandValidator : AbstractValidator<CreateS7PlusDataSourceCommand>
{
    public CreateS7PlusDataSourceCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.Host).NotEmpty().WithMessage("Host is required.");
    }
}
