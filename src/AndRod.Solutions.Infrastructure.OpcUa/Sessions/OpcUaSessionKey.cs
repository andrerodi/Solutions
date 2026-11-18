using System.Security.Cryptography;
using System.Text;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// Identifies which data sources can share one OPC UA session: the same server endpoint, opened with the same
/// security and logged in as the same user.
/// </summary>
/// <remarks>
/// The user is part of the key because an OPC UA session is activated for exactly one identity; data sources
/// that log in to the same server as different users need separate sessions.
/// The password is only kept as a SHA-256 hash, so two keys can be compared without holding the plain text.
/// </remarks>
internal sealed record OpcUaSessionKey(
    string EndpointUrl,
    MessageSecurityMode SecurityMode,
    string SecurityPolicyUri,
    string UserName,
    string PasswordHash
)
{
    /// <summary>The user name of an anonymous session.</summary>
    public const string ANONYMOUS_USER_NAME = "";

    public bool IsAnonymous => UserName == ANONYMOUS_USER_NAME;

    /// <summary>Builds the key for the server and login described by <paramref name="configuration"/>.</summary>
    public static OpcUaSessionKey From(OpcUaDataSourceConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        string securityPolicyUri = ToSecurityPolicyUri(configuration.SecurityPolicy);
        // An empty password means anonymous access (see OpcUaDataSourceConfiguration.Password), regardless of
        // the user name, so all anonymous data sources of a server share one session.
        bool anonymous = configuration.Password.IsEmpty;

        return new OpcUaSessionKey(
            NormalizeEndpointUrl(configuration.EndpointUrl),
            securityPolicyUri == SecurityPolicies.None ? MessageSecurityMode.None : MessageSecurityMode.SignAndEncrypt,
            securityPolicyUri,
            anonymous ? ANONYMOUS_USER_NAME : configuration.UserName,
            anonymous ? string.Empty : Hash(configuration.Password.Value)
        );
    }

    /// <summary>
    /// Accepts a policy name (<c>None</c>, <c>Basic256Sha256</c>, ...) or a full policy URI
    /// (<c>http://opcfoundation.org/UA/SecurityPolicy#Basic256Sha256</c>).
    /// </summary>
    internal static string ToSecurityPolicyUri(string securityPolicy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(securityPolicy);

        string trimmed = securityPolicy.Trim();

        return trimmed.Contains('#', StringComparison.Ordinal) ? trimmed : SecurityPolicies.BaseUri + trimmed;
    }

    /// <summary>
    /// Makes URLs that point to the same endpoint equal, e.g. <c>opc.tcp://PLC1:4840/</c> and
    /// <c>opc.tcp://plc1:4840</c>. Host names and IP addresses of the same machine are not resolved.
    /// </summary>
    internal static string NormalizeEndpointUrl(Uri endpointUrl)
    {
        ArgumentNullException.ThrowIfNull(endpointUrl);

        // Uri lower-cases scheme and host; query and fragment are not part of an OPC UA endpoint.
        return endpointUrl.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    private static string Hash(string value)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    /// <summary>Never contains the password hash, so the key can be logged.</summary>
    public override string ToString()
    {
        string user = IsAnonymous ? "anonymous" : UserName;

        return $"{user}@{EndpointUrl} ({SecurityMode}, {SecurityPolicyUri})";
    }
}
