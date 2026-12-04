using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using AndRod.Solutions.Domain.DataSources;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.Routes;

/// <summary>Identity of a <see cref="RouteSource"/> within its <see cref="Route"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct RouteSourceId : IStronglyTypedId<RouteSourceId, Guid>
{
    public static RouteSourceId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<RouteSourceId>();
    }
}

/// <summary>
/// One input of a <see cref="Route"/>. References the <see cref="DataSource"/> by id only.
/// </summary>
/// <remarks>Settings that belong to this binding rather than to the source go here.</remarks>
public sealed class RouteSource : Entity<RouteSourceId>
{
    private RouteSource() { } // EF

    private RouteSource(DataSourceId sourceId)
        : base(RouteSourceId.New())
    {
        SourceId = sourceId;
    }

    /// <summary>The data source values are read from.</summary>
    public DataSourceId SourceId { get; private set; }

    internal static RouteSource Create(DataSourceId sourceId) => new(sourceId);
}

internal sealed class RouteSourceValidator : AbstractValidator<RouteSource>
{
    public static readonly RouteSourceValidator Instance = new();

    public RouteSourceValidator()
    {
        RuleFor(x => x.SourceId).Must(id => id.IsInitialized()).WithMessage("Route source is required.");
    }
}
