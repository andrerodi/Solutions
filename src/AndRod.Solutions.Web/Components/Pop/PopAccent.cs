namespace AndRod.Solutions.Web.Components.Pop;

/// <summary>The color of a dialog or panel: the same as the cards of what it is about on the node board.</summary>
public enum PopAccent
{
    Source,
    Route,
    Target,
    Danger,
}

/// <summary>The CSS classes of the accents (see <c>wwwroot/pop.css</c>).</summary>
public static class PopAccents
{
    /// <summary>The class that colors an element in <paramref name="accent"/>.</summary>
    public static string Class(this PopAccent accent) =>
        accent switch
        {
            PopAccent.Source => "pop-source",
            PopAccent.Route => "pop-route",
            PopAccent.Target => "pop-target",
            _ => "pop-danger",
        };
}

/// <summary>MudBlazor colors as CSS, for styles that tint with them.</summary>
public static class PopColors
{
    /// <summary>The palette variable of <paramref name="color"/>; <see cref="MudBlazor.Color.Default"/> is grey.</summary>
    public static string CssVar(this MudBlazor.Color color) =>
        color switch
        {
            MudBlazor.Color.Default or MudBlazor.Color.Inherit or MudBlazor.Color.Transparent =>
                "var(--mud-palette-text-disabled)",
            _ => $"var(--mud-palette-{color.ToString().ToLowerInvariant()})",
        };
}
