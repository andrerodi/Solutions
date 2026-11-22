using System.Text.RegularExpressions;
using FluentValidation;

namespace AndRod.Solutions.Domain.DataSources.OpcUa;

/// <summary>
/// Represents an OPC UA variable endpoint in the domain model.
/// </summary>
public sealed class OpcUaDataSourceVariable : DataSourceVariable
{
    private OpcUaDataSourceVariable() { } // EF

    private OpcUaDataSourceVariable(string path, string name)
        : base(path, name) { }

    /// <summary>
    /// Creates a new instance of <see cref="OpcUaDataSourceVariable"/> with the specified path.
    /// </summary>
    /// <param name="path">The path of the OPC UA variable endpoint.</param>
    /// <param name="name">
    /// The human readable name, typically the node's display name, e.g. <c>Temperature</c>. If <c>null</c> or
    /// blank, the identifier part of <paramref name="path"/> is used, see <see cref="NameOf"/>.
    /// </param>
    /// <returns>A new instance of <see cref="OpcUaDataSourceVariable"/>.</returns>
    public static OpcUaDataSourceVariable Create(string path, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(path);

        return new OpcUaDataSourceVariable(
            path,
            string.IsNullOrWhiteSpace(name) ? NameOf(path) : name.Trim()
        );
    }

    /// <summary>
    /// The identifier of a node id without its namespace and type prefix, e.g. <c>Machine1.Temperature</c>
    /// for <c>ns=2;s=Machine1.Temperature</c> and <c>2258</c> for <c>i=2258</c>. Returns
    /// <paramref name="path"/> as is if it is no node id.
    /// </summary>
    public static string NameOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        ReadOnlySpan<char> rest = path;

        if (rest.StartsWith("ns=", StringComparison.Ordinal) || rest.StartsWith("nsu=", StringComparison.Ordinal))
        {
            // A namespace URI has ';' escaped as %3B, so the first ';' ends the prefix.
            int separator = rest.IndexOf(';');
            rest = separator < 0 ? rest : rest[(separator + 1)..];
        }

        if (rest is [_, '=', _, ..])
        {
            rest = rest[2..];
        }

        return rest.IsWhiteSpace() ? path : rest.ToString();
    }
}

/// <summary>
/// Validator for <see cref="OpcUaDataSourceVariable"/> instances,
/// ensuring that the path is a valid OPC UA NodeId string
/// (OPC 10000-6, §5.3.1.10): <c>[ns=&lt;index&gt;;|nsu=&lt;uri&gt;;]&lt;type&gt;=&lt;identifier&gt;</c>.
/// </summary>
/// <remarks>
/// Server time: ns=0;i=2258 — Server/ServerStatus/CurrentTime
/// A device temperature: ns=2;s=Machine1.Temperature
/// A motor speed: ns=2;s=Machine1.Motor.Speed
/// A tank level: ns=2;s=Tank01.Level
/// A boolean machine state: ns=2;s=Machine1.Running
/// </remarks>
internal sealed partial class OpcUaDataSourceVariableValidator
    : AbstractValidator<OpcUaDataSourceVariable>
{
    private const string OPC_UA_NODE_ID_PATTERN = """
        ^
        (?:                                       # optional namespace prefix
            ns=(?:6553[0-5]|655[0-2][0-9]|65[0-4][0-9]{2}|6[0-4][0-9]{3}|[1-5][0-9]{4}|[1-9][0-9]{0,3}|0);  # UInt16 index
          | nsu=[^;]+;                            # namespace URI (';' must be escaped as %3B)
        )?
        (?:
            i=(?:429496729[0-5]|42949672[0-8][0-9]|4294967[01][0-9]{2}|429496[0-6][0-9]{3}|42949[0-5][0-9]{4}
                |4294[0-8][0-9]{5}|429[0-3][0-9]{6}|42[0-8][0-9]{7}|4[01][0-9]{8}|[1-3][0-9]{9}|[1-9][0-9]{0,8}|0)  # UInt32
          | s=.+                                  # string identifier
          | g=[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}  # GUID
          | b=(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{4}|[A-Za-z0-9+/]{3}=|[A-Za-z0-9+/]{2}==)  # ByteString (Base64)
        )
        $
        """;

    [GeneratedRegex(
        OPC_UA_NODE_ID_PATTERN,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant
    )]
    private static partial Regex OpcUaNodeIdRegex();

    public OpcUaDataSourceVariableValidator(
        IValidator<DataSourceVariable> variableEndpointValidator
    )
    {
        // Use base validator
        Include(variableEndpointValidator);

        RuleFor(endpoint => endpoint.Path)
            .Matches(OpcUaNodeIdRegex())
            .WithMessage(INVALID_PATH_MESSAGE);
    }

    internal const string INVALID_PATH_MESSAGE = "The path must be a valid OPC UA variable endpoint path.";

    /// <summary>Whether <paramref name="path"/> is a valid OPC UA node id. <c>null</c> is left to the general rules.</summary>
    internal static bool IsValidNodeId(string? path) => path is null || OpcUaNodeIdRegex().IsMatch(path);
}