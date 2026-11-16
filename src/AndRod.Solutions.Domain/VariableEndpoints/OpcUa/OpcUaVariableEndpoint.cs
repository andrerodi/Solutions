using FluentValidation;

namespace AndRod.Solutions.Domain.VariableEndpoints.OpcUa;

/// <summary>
/// Represents an OPC UA variable endpoint in the domain model.
/// </summary>
public sealed class OpcUaVariableEndpoint : VariableEndpoint
{
    private OpcUaVariableEndpoint() { } // EF

    private OpcUaVariableEndpoint(string path)
        : base(path) { }

    public static OpcUaVariableEndpoint Create(string path)
    {
        return new OpcUaVariableEndpoint(path);
    }
}

/// <summary>
/// Validator for <see cref="OpcUaVariableEndpoint"/> instances,
/// ensuring that the path is a valid OPC UA variable endpoint path.
/// </summary>
internal sealed class OpcUaVariableEndpointValidator : AbstractValidator<OpcUaVariableEndpoint>
{
    const string OPC_UA_PATH_PATTERN =
        @"^opc\.ua:\/\/[a-zA-Z0-9\-\.]+(:[0-9]+)?\/[a-zA-Z0-9\-\.\/]+$";

    public OpcUaVariableEndpointValidator(IValidator<VariableEndpoint> variableEndpointValidator)
    {
        // Use base validator
        Include(variableEndpointValidator);

        // Regex pattern for OPC UA variable endpoint path validation
        RuleFor(endpoint => endpoint.Path)
            .Matches(OPC_UA_PATH_PATTERN)
            .WithMessage("The path must be a valid OPC UA variable endpoint path.");
    }
}
