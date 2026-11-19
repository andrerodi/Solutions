using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;

namespace AndRod.Solutions.Web.Browsing;

/// <summary>
/// The OPC UA server the browser page connects to, bound from the <see cref="SECTION_NAME"/> configuration section.
/// </summary>
/// <example>
/// <code>
/// "OpcUaBrowser": {
///   "EndpointUrl": "opc.tcp://plc:4840",
///   "SecurityPolicy": "Basic256Sha256",
///   "UserName": "operator"
/// }
/// </code>
/// Supply the password from user-secrets or the environment (<c>OpcUaBrowser__Password</c>), not appsettings.json.
/// </example>
public sealed class OpcUaBrowserOptions
{
    public const string SECTION_NAME = "OpcUaBrowser";

    /// <summary>The endpoint, e.g. <c>opc.tcp://plc:4840</c>.</summary>
    public string? EndpointUrl { get; set; }

    /// <summary>The security policy, e.g. <c>None</c> or <c>Basic256Sha256</c>.</summary>
    public string SecurityPolicy { get; set; } = "None";

    /// <summary>The user name; empty for anonymous login.</summary>
    public string? UserName { get; set; }

    /// <summary>The password; empty for anonymous login.</summary>
    public string? Password { get; set; }

    /// <summary>The connection settings for an OPC UA data source, or the reason they are invalid.</summary>
    public Result<OpcUaDataSourceConfiguration> ToConfiguration()
    {
        if (
            !Uri.TryCreate(EndpointUrl, UriKind.Absolute, out Uri? endpoint)
            || endpoint.Scheme != "opc.tcp"
        )
        {
            return Result.Invalid(
                new ValidationError(
                    $"{SECTION_NAME}:{nameof(EndpointUrl)} must be an opc.tcp:// URL, but is '{EndpointUrl}'."
                )
            );
        }

        Secret password = Secret.Empty;

        if (!string.IsNullOrEmpty(Password))
        {
            Result<Secret> created = Secret.Create(Password);

            if (!created.IsSuccess)
            {
                return Result.Invalid(created.ValidationErrors);
            }

            password = created.Value;
        }

        string userName = string.IsNullOrEmpty(UserName) ? "anonymous" : UserName;

        return OpcUaDataSourceConfiguration.Create(endpoint, SecurityPolicy, userName, password);
    }
}
