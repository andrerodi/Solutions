using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;

/// <summary>A variable of the test server, below <c>Objects/Machine1</c>.</summary>
internal sealed record TestVariable(
    string Name,
    NodeId DataType,
    Variant InitialValue,
    int ValueRank = ValueRanks.Scalar
);

/// <summary>What <see cref="TestOpcUaServer"/> exposes. Restart the server with other options to change its model.</summary>
internal sealed record TestOpcUaServerOptions
{
    public static readonly TestVariable Temperature = new("Temperature", DataTypeIds.Double, 21.5);
    public static readonly TestVariable Running = new("Running", DataTypeIds.Boolean, true);
    public static readonly TestVariable Counter = new("Counter", DataTypeIds.Int32, 0);
    public static readonly TestVariable State = new("State", DataTypeIds.String, "Idle");
    public static readonly TestVariable Setpoints = new(
        "Setpoints",
        DataTypeIds.Double,
        new Variant(new[] { 1.5, 2.5, 3.5 }),
        ValueRanks.OneDimension
    );

    public IReadOnlyList<TestVariable> Variables { get; init; } =
        [Temperature, Running, Counter, State, Setpoints];

    /// <summary>
    /// Namespaces registered before the test namespace, which moves the test namespace to a higher index, as
    /// when a server loads an additional model after a restart.
    /// </summary>
    public IReadOnlyList<string> NamespaceUrisBefore { get; init; } = [];

    /// <summary>
    /// Users that may log in with user name and password. If empty, the server accepts anonymous logins only;
    /// otherwise it accepts user name and password only.
    /// </summary>
    public IReadOnlyDictionary<string, string> Users { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Adds the structured data type <c>PositionDataType { X, Y: Double }</c> with an incomplete
    /// <c>DataTypeDefinition</c> (no base type and default encoding, as OPC PLC serves the types of NodeSet2 files),
    /// and the variable <see cref="TestNodeManager.POSITION_NAME"/> of it with the value <c>{ X = 1.5, Y = -2.5 }</c>.
    /// </summary>
    public bool IncompleteStructure { get; init; }

    /// <summary>
    /// Adds the variable <see cref="TestNodeManager.MOTOR_NAME"/> as a Siemens S7-1500 exposes a struct: a variable
    /// whose members are child variables, <c>Speed</c> (Double, 1200) and <c>Running</c> (Boolean, true), with a
    /// <c>Diagnostics</c> member that the user may not read.
    /// </summary>
    public bool StructureWithMembers { get; init; }
}
