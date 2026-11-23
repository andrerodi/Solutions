using Ardalis.Result;

namespace AndRod.Solutions.Web.Setup;

/// <summary>How the pages show failed results.</summary>
public static class ResultMessages
{
    /// <summary>The messages to show for a failed result, one per error.</summary>
    public static IReadOnlyList<string> Of(Ardalis.Result.IResult result)
    {
        IEnumerable<string> messages = result.Status == ResultStatus.Invalid
            ? result.ValidationErrors.Select(e => e.ErrorMessage)
            : result.Errors;

        string[] distinct = [.. messages.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct()];

        return distinct.Length > 0 ? distinct : [$"The request failed ({result.Status})."];
    }
}
