using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using AndRod.Solutions.Domain.DataTargets;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.Routes;

/// <summary>Identity of a <see cref="RouteTarget"/> within its <see cref="Route"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct RouteTargetId : IStronglyTypedId<RouteTargetId, Guid>
{
    public static RouteTargetId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<RouteTargetId>();
    }
}

/// <summary>
/// One output of a <see cref="Route"/>. References the <see cref="DataTarget"/> by id only.
/// </summary>
/// <remarks>Settings that belong to this binding rather than to the target (e.g. a topic) go here.</remarks>
public sealed class RouteTarget : Entity<RouteTargetId>
{
    private RouteTarget() { } // EF

    private RouteTarget(DataTargetId targetId)
        : base(RouteTargetId.New())
    {
        TargetId = targetId;
    }

    /// <summary>The data target values are sent to.</summary>
    public DataTargetId TargetId { get; private set; }

    internal static RouteTarget Create(DataTargetId targetId) => new(targetId);
}

internal sealed class RouteTargetValidator : AbstractValidator<RouteTarget>
{
    public static readonly RouteTargetValidator Instance = new();

    public RouteTargetValidator()
    {
        RuleFor(x => x.TargetId)
            .Must(id => id.IsInitialized())
            .WithMessage("Route target is required.");
    }
}
