using AndRod.Solutions.Application.DataSources.GetDataSources;
using AndRod.Solutions.Application.DataTargets.GetDataTargets;
using AndRod.Solutions.Application.Health;
using AndRod.Solutions.Application.Routes.GetRoutes;
using AndRod.Solutions.Infrastructure.FlowStatistics;
using System.Globalization;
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

    /// <summary>The data points that went through it since the app started; <c>null</c> if none yet.</summary>
    public FlowCount? Count { get; set; }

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

/// <summary>Short texts for the counts on the nodes, e.g. <c>12.4k</c> and <c>120/s</c>.</summary>
public static class FlowCountText
{
    public static string Compact(long value) =>
        value switch
        {
            < 1_000 => value.ToString(CultureInfo.CurrentCulture),
            < 1_000_000 => Scaled(value / 1e3, "k"),
            < 1_000_000_000 => Scaled(value / 1e6, "M"),
            _ => Scaled(value / 1e9, "G"),
        };

    public static string Rate(double perSecond) =>
        perSecond switch
        {
            <= 0 => "0/s",
            < 10 => $"{perSecond.ToString("0.#", CultureInfo.CurrentCulture)}/s",
            < 1_000 => $"{perSecond.ToString("0", CultureInfo.CurrentCulture)}/s",
            _ => $"{Compact((long)perSecond)}/s",
        };

    /// <summary>One decimal below 100 (<c>12.4k</c>), none above (<c>124k</c>).</summary>
    private static string Scaled(double value, string unit) =>
        (value < 100 ? Math.Floor(value * 10) / 10 : Math.Floor(value)).ToString("0.#", CultureInfo.CurrentCulture)
        + unit;
}

/// <summary>CSS class and text for health results.</summary>
public static class FlowHealth
{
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
