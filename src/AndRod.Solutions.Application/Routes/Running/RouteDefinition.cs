using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;

namespace AndRod.Solutions.Application.Routes.Running;

/// <summary>A <see cref="Route"/> with the source and targets it refers to, as loaded for running.</summary>
internal sealed record RouteDefinition(Route Route, DataSource Source, IReadOnlyList<DataTarget> Targets)
{
    /// <summary>
    /// Changes whenever the route, its source or one of its targets is saved, so a running route is restarted
    /// with the new configuration. Relies on <c>Version</c> being incremented on every save of an aggregate.
    /// </summary>
    /// <remarks>Computed on each access, so a <c>with</c> copy never carries a stale value.</remarks>
    public string Revision =>
        $"{Route.Version}|{Source.Id}:{Source.Version}|"
        + string.Join(',', Targets.OrderBy(t => t.Id.Value).Select(t => $"{t.Id}:{t.Version}"));
}
