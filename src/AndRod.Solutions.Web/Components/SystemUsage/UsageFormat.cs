using System.Globalization;
using MudBlazor;

namespace AndRod.Solutions.Web.Components.SystemUsage;

/// <summary>How the system page writes values, and when it marks them as a warning or an error.</summary>
internal static class UsageFormat
{
    private static readonly string[] ByteUnits = ["B", "KB", "MB", "GB", "TB"];

    public static string? Percent(double? ratio) =>
        ratio is { } r ? (r * 100).ToString(r < 0.1 ? "0.0" : "0", CultureInfo.CurrentCulture) + " %" : null;

    public static string? Bytes(double? bytes)
    {
        if (bytes is not { } value)
        {
            return null;
        }

        int unit = 0;

        while (Math.Abs(value) >= 1024 && unit < ByteUnits.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(unit == 0 || value >= 100 ? "0" : "0.0", CultureInfo.CurrentCulture)
            + " "
            + ByteUnits[unit];
    }

    public static string? Milliseconds(double? seconds) =>
        seconds is { } s ? (s * 1000).ToString(s < 0.01 ? "0.0" : "0", CultureInfo.CurrentCulture) + " ms" : null;

    public static string? Duration(double? seconds)
    {
        if (seconds is not { } s)
        {
            return null;
        }

        TimeSpan duration = TimeSpan.FromSeconds(s);

        return duration.TotalDays >= 1 ? $"{(int)duration.TotalDays} d {duration.Hours} h"
            : duration.TotalHours >= 1 ? $"{duration.Hours} h {duration.Minutes} min"
            : $"{duration.Minutes} min";
    }

    /// <summary><see cref="Color.Error"/> from <paramref name="error"/> on, <see cref="Color.Warning"/> from <paramref name="warning"/>.</summary>
    public static Color Severity(double? value, double warning, double error) =>
        value >= error ? Color.Error
        : value >= warning ? Color.Warning
        : value is null ? Color.Default
        : Color.Success;
}
