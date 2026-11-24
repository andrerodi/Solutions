using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.UpdateS7PlusDataSource;

/// <summary>
/// Changes the name, PLC, login and intervals of an S7comm-Plus data source. Its variables stay. When the PLC, login or
/// intervals change, the poll budget is checked first (see <see cref="IS7PlusPollBudgetCheck"/>).
/// </summary>
/// <param name="Version">The version the edit is based on, see <c>S7PlusDataSourceDetails.Version</c>.</param>
/// <param name="UserName">The user to log in as, for PLCs with user management; empty for none.</param>
/// <param name="NewPassword">A new password; empty keeps the stored one (or, with <paramref name="ClearPassword"/>, none).</param>
/// <param name="ClearPassword">Removes the stored password; <paramref name="NewPassword"/> must then be empty.</param>
/// <returns>
/// Whether the poll budget was checked, with a warning to show if it could not be;
/// <see cref="ResultStatus.Invalid"/> (nothing saved) if a data source's max poll interval would break.
/// </returns>
public sealed record UpdateS7PlusDataSourceCommand(
    DataSourceId Id,
    long Version,
    string Name,
    string Host,
    S7PlusSecurityMode SecurityMode,
    string? UserName,
    string? NewPassword,
    TimeSpan PollInterval,
    TimeSpan MaxPollInterval,
    bool ClearPassword = false
) : ICommand<Result<PollBudgetCheck>>
{
    // The password must not end up in logs.
    public override string ToString() =>
        $"{nameof(UpdateS7PlusDataSourceCommand)} {{ Id = {Id}, Version = {Version}, Name = {Name}, Host = {Host}, SecurityMode = {SecurityMode}, UserName = {UserName}, PollInterval = {PollInterval}, MaxPollInterval = {MaxPollInterval}, ClearPassword = {ClearPassword} }}";
}

internal sealed class UpdateS7PlusDataSourceCommandValidator : AbstractValidator<UpdateS7PlusDataSourceCommand>
{
    public UpdateS7PlusDataSourceCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.Host).NotEmpty().WithMessage("Host is required.");
        RuleFor(x => x.NewPassword)
            .Empty()
            .When(x => x.ClearPassword)
            .WithMessage("A new password cannot be set while the password is being cleared.");
    }
}
