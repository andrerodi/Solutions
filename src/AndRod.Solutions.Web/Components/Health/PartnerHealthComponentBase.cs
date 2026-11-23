using AndRod.Solutions.Application.Health;
using Microsoft.AspNetCore.Components;

namespace AndRod.Solutions.Web.Components.Health;

/// <summary>
/// A component that shows partner health and re-renders whenever the <see cref="PartnerHealthChecker"/> finishes
/// a round of checks.
/// </summary>
public abstract class PartnerHealthComponentBase : ComponentBase, IDisposable
{
    [Inject]
    protected PartnerHealthChecker HealthChecker { get; set; } = default!;

    protected override void OnInitialized()
    {
        HealthChecker.Changed += OnHealthChanged;
    }

    public void Dispose()
    {
        HealthChecker.Changed -= OnHealthChanged;
        GC.SuppressFinalize(this);
    }

    // Raised on a background thread: InvokeAsync moves the render onto the circuit's dispatcher.
    private void OnHealthChanged() => _ = InvokeAsync(StateHasChanged);
}
