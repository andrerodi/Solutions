using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;

namespace AndRod.Solutions.Application.DataSources.S7Plus;

/// <summary>The outcome of a save-time poll budget check that allows saving.</summary>
/// <param name="WasChecked">
/// <c>false</c> if the PLC could not be reached, so the intervals were not measured; <c>true</c> if they fit, or
/// nothing needed checking.
/// </param>
/// <param name="Warning">Why the intervals were not checked, to show to the user; <c>null</c> if they were.</param>
public sealed record PollBudgetCheck(bool WasChecked, string? Warning)
{
    /// <summary>The intervals fit, or nothing needed checking.</summary>
    public static PollBudgetCheck Passed { get; } = new(WasChecked: true, Warning: null);
}

/// <summary>
/// Checks, before an S7 data source is saved, whether its PLC can be read fast enough for every data source that polls
/// it: this one with its new variables or intervals, and the others already polling the same PLC.
/// </summary>
/// <remarks>Advisory against a moment in time; the runtime health is the authority.</remarks>
public interface IS7PlusPollBudgetCheck
{
    /// <summary>The warning when the PLC could not be reached, see <see cref="PollBudgetCheck.Warning"/>.</summary>
    public const string UNREACHABLE_WARNING = "The PLC could not be reached, so the poll intervals were not checked.";

    /// <summary>
    /// Measures how long reading <paramref name="changed"/>'s variables, together with what the PLC's poller already
    /// reads for other data sources, takes, and whether every one of those data sources still gets its values within
    /// its max poll interval.
    /// </summary>
    /// <param name="changed">The data source as it would be saved (not saved yet).</param>
    /// <returns>
    /// <see cref="ResultStatus.Invalid"/> with the reason if a data source's max poll interval would break; success
    /// with <see cref="PollBudgetCheck.WasChecked"/> <c>false</c> and <see cref="UNREACHABLE_WARNING"/> when the PLC
    /// could not be reached.
    /// </returns>
    Task<Result<PollBudgetCheck>> CheckAsync(S7PlusDataSource changed, CancellationToken ct);
}
