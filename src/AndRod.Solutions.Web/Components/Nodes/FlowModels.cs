using AndRod.Solutions.Application.DataSources.GetDataSources;
using AndRod.Solutions.Application.DataTargets.GetDataTargets;
using AndRod.Solutions.Application.Health;
using AndRod.Solutions.Application.Routes.GetRoutes;
using Blazor.Diagrams.Core.Anchors;
using Blazor.Diagrams.Core.Geometry;
using Blazor.Diagrams.Core.Models;
using Blazor.Diagrams.Core.Models.Base;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Web.Components.Nodes;

/// <summary>What a port is for, which decides what it may be connected to.</summary>
public enum FlowPortRole
{
    SourceOut,
    RouteIn,
    RouteOut,
    TargetIn,
}

/// <summary>What the node widgets ask the page to do.</summary>
public interface IFlowActions
{
    Task EditSourceAsync(DataSourceSummary source);
    Task EditVariablesAsync(DataSourceSummary source);
    Task DeleteSourceAsync(DataSourceSummary source);
    Task EditTargetAsync(DataTargetSummary target);
    Task DeleteTargetAsync(DataTargetSummary target);
    Task EditRouteAsync(RouteSummary route);
    Task DeleteRouteAsync(RouteSummary route);
}

/// <summary>A port that only connects along the data flow: source → route → target, or source → target.</summary>
public sealed class FlowPort(NodeModel parent, PortAlignment alignment, FlowPortRole role)
    : PortModel(parent, alignment, null, null)
{
    public FlowPortRole Role { get; } = role;

    public override bool CanAttachTo(ILinkable other) =>
        other is FlowPort port && port.Parent != Parent && Connects(Role, port.Role);

    private static bool Connects(FlowPortRole a, FlowPortRole b) =>
        (a, b) switch
        {
            (FlowPortRole.SourceOut, FlowPortRole.RouteIn or FlowPortRole.TargetIn) => true,
            (FlowPortRole.RouteOut, FlowPortRole.TargetIn) => true,
            (FlowPortRole.RouteIn or FlowPortRole.TargetIn, FlowPortRole.SourceOut) => true,
            (FlowPortRole.TargetIn, FlowPortRole.RouteOut) => true,
            _ => false,
        };
}

/// <summary>A node of the flow board, with the latest health of what it shows.</summary>
public abstract class FlowNode(Point position, IFlowActions actions) : NodeModel(position)
{
    public IFlowActions Actions { get; } = actions;

    public HealthStatus? Health { get; set; }

    public string? HealthText { get; set; }

    /// <summary>Plays the fade-in animation, delayed by this many milliseconds; <c>null</c> to not animate.</summary>
    public int? EnterDelay { get; set; }
}

public sealed class SourceNode : FlowNode
{
    public SourceNode(DataSourceSummary source, Point position, IFlowActions actions)
        : base(position, actions)
    {
        Source = source;
        Out = (FlowPort)AddPort(new FlowPort(this, PortAlignment.Right, FlowPortRole.SourceOut));
    }

    public DataSourceSummary Source { get; }

    public FlowPort Out { get; }
}

public sealed class RouteNode : FlowNode
{
    public RouteNode(RouteSummary route, Point position, IFlowActions actions)
        : base(position, actions)
    {
        Route = route;
        In = (FlowPort)AddPort(new FlowPort(this, PortAlignment.Left, FlowPortRole.RouteIn));
        Out = (FlowPort)AddPort(new FlowPort(this, PortAlignment.Right, FlowPortRole.RouteOut));
    }

    public RouteSummary Route { get; }

    public FlowPort In { get; }

    public FlowPort Out { get; }
}

public sealed class TargetNode : FlowNode
{
    public TargetNode(DataTargetSummary target, Point position, IFlowActions actions)
        : base(position, actions)
    {
        Target = target;
        In = (FlowPort)AddPort(new FlowPort(this, PortAlignment.Left, FlowPortRole.TargetIn));
    }

    public DataTargetSummary Target { get; }

    public FlowPort In { get; }
}

/// <summary>A link of the flow board; a draft while the user drags it out of a port.</summary>
public sealed class FlowLink : LinkModel
{
    public FlowLink(FlowPort source, FlowPort target)
        : base(source, target) { }

    public FlowLink(Anchor source, Anchor target)
        : base(source, target)
    {
        IsDraft = true;
    }

    public bool IsDraft { get; }

    public HealthStatus? Health { get; set; }
}

/// <summary>Combines health results: the worst one wins, and anything not checked yet is unknown.</summary>
public static class FlowHealth
{
    public static HealthStatus? Worst(params IEnumerable<HealthStatus?> statuses)
    {
        HealthStatus? worst = HealthStatus.Healthy;
        bool unknown = false;

        foreach (HealthStatus? status in statuses)
        {
            if (status is null)
            {
                unknown = true;
            }
            else if (status < worst)
            {
                worst = status;
            }
        }

        return worst == HealthStatus.Healthy && unknown ? null : worst;
    }

    public static string CssClass(HealthStatus? status) =>
        status switch
        {
            HealthStatus.Healthy => "health-ok",
            HealthStatus.Degraded => "health-warn",
            HealthStatus.Unhealthy => "health-bad",
            _ => "health-unknown",
        };

    public static string Text(PartnerHealth? health) =>
        health switch
        {
            null => "Not checked yet",
            { Status: HealthStatus.Healthy } => "Available",
            { Status: HealthStatus.Degraded } => $"Degraded: {health.Description}",
            _ => $"Unavailable: {health.Description}",
        };
}
