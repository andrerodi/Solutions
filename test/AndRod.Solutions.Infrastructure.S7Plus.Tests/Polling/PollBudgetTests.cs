using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using Ardalis.Result;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Polling;

public class PollBudgetTests
{
    private static PollBudgetParticipant P(string name, int poll, int max, bool changed = false) =>
        new(name, TimeSpan.FromMilliseconds(poll), TimeSpan.FromMilliseconds(max), changed);

    [Fact]
    public void Evaluate_Fits_Success()
    {
        var r = PollBudget.Evaluate(TimeSpan.FromMilliseconds(100), 1000, [P("A", 500, 1000, true)]);
        Assert.True(r.IsSuccess);
    }

    [Fact]
    public void Evaluate_OwnSourceTooTight_InvalidWithNeeded()
    {
        var r = PollBudget.Evaluate(TimeSpan.FromMilliseconds(100), 1000, [P("A", 1000, 1000, true)]);
        Assert.True(r.IsInvalid());
        Assert.Equal(
            "Reading 1,000 tags takes about 100 ms; with a poll interval of 1000 ms the max poll interval must be at least 1150 ms.",
            r.ValidationErrors.Single().ErrorMessage
        );
    }

    [Fact]
    public void Evaluate_BreaksOther_NamesIt()
    {
        var r = PollBudget.Evaluate(TimeSpan.FromMilliseconds(560), 4000, [P("Press-01", 500, 1000)]);
        Assert.Equal(
            "Would break 'Press-01' (poll 500 ms, max 1000 ms): reading 4,000 tags takes about 560 ms.",
            r.ValidationErrors.Single().ErrorMessage
        );
    }

    [Fact]
    public void Evaluate_EqualPollAndMax_AlwaysInvalid()
    {
        var r = PollBudget.Evaluate(TimeSpan.FromMilliseconds(1), 1, [P("A", 1000, 1000, true)]);
        Assert.True(r.IsInvalid());
    }
}
