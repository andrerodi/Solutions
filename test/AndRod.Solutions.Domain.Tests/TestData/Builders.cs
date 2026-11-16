using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;

namespace AndRod.Solutions.Domain.Tests.TestData;

internal static class Builders
{
    public const string VALID_OPC_UA_PATH = "opc.ua://plc-01.local:4840/ns2/Line1/Temperature";

    public static OpcUaEndpointSourceConfiguration OpcUaConfiguration(string url = "opc.tcp://plc-01.local:4840") =>
        OpcUaEndpointSourceConfiguration.Create(new Uri(url, UriKind.RelativeOrAbsolute), PasswordHash.FromHash("hash"));

    public static OpcUaEndpointSource OpcUaSource(string name = "Line 1") =>
        OpcUaEndpointSource.Create(name, OpcUaConfiguration());
}
