using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.VariableEndpoints;

/// <summary>Identity of a <see cref="VariableEndpoint"/> within its <see cref="EndpointSource"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct VariableEndpointId : IStronglyTypedId<VariableEndpointId, Guid>
{
    public static VariableEndpointId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<VariableEndpointId>();
    }
}

public interface IVariableEndpoint
{
    /// <summary>
    /// The path of the variable endpoint, which is used to identify the endpoint in the system.
    /// </summary>
    public string Path { get; }
}

public abstract class VariableEndpoint : Entity<VariableEndpointId>, IVariableEndpoint
{
    public string Path { get; private set; }

#pragma warning disable CS8618 // EF Core sets Path during rehydration.
    protected VariableEndpoint() { } // EF
#pragma warning restore CS8618

    protected VariableEndpoint(string path)
        : base(VariableEndpointId.New())
    {
        ArgumentNullException.ThrowIfNull(path);
        Path = path;
    }
}

internal sealed class VariableEndpointValidator : AbstractValidator<VariableEndpoint>
{
    public static readonly VariableEndpointValidator Instance = new();

    public VariableEndpointValidator()
    {
        RuleFor(x => x.Path)
            .NotEmpty()
            .WithMessage("Path is required.")
            .MinimumLength(3)
            .WithMessage("Path must be at least 3 characters long.")
            .MaximumLength(200)
            .WithMessage("Path must not exceed 200 characters.");
    }
}