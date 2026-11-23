using System.Text.Json;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataPoints;
using Ardalis.Result;
using MudBlazor;

namespace AndRod.Solutions.Web.Browsing;

/// <summary>How the pages show values, qualities and failed results.</summary>
public static class DataPointDisplay
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static Color QualityColor(DataQuality quality) =>
        quality switch
        {
            DataQuality.Good => Color.Success,
            DataQuality.Uncertain => Color.Warning,
            _ => Color.Error,
        };

    public static string Format(object? value) =>
        value switch
        {
            null => "<null>",
            string s => $"\"{s}\"",
            // Structures and arrays: dictionaries, nested arrays and JSON elements.
            IFormattable formattable => formattable.ToString(null, null),
            _ => JsonSerializer.Serialize(value, IndentedJson),
        };

    public static string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");

    public static string Describe(Ardalis.Result.IResult result) =>
        result.Status == ResultStatus.Invalid
            ? string.Join("; ", result.ValidationErrors.Select(e => e.ErrorMessage))
            : $"{result.Status}: {string.Join("; ", result.Errors)}";
}
