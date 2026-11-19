using Opc.Ua;
using Opc.Ua.Server;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests.Server;

/// <summary>
/// The address space of <see cref="TestOpcUaServer"/>: an <c>Objects/Machine1</c> folder with one variable per
/// entry of <see cref="TestOpcUaServerOptions.Variables"/>, in the namespace <see cref="TestOpcUaServer.NAMESPACE_URI"/>.
/// </summary>
internal sealed class TestNodeManager : CustomNodeManager2
{
    public const string FOLDER_NAME = "Machine1";

    private readonly TestOpcUaServerOptions _options;
    private readonly Dictionary<string, BaseDataVariableState> _variables = [];

    public TestNodeManager(
        IServerInternal server,
        ApplicationConfiguration configuration,
        TestOpcUaServerOptions options
    )
        : base(server, configuration, [.. NamespaceUrisOf(options)])
    {
        _options = options;
    }

    /// <summary>
    /// The namespaces this manager registers: the extra ones first, so they get the lower indexes and shift the
    /// index of <see cref="TestOpcUaServer.NAMESPACE_URI"/>.
    /// </summary>
    public static string[] NamespaceUrisOf(TestOpcUaServerOptions options)
    {
        return [.. options.NamespaceUrisBefore, TestOpcUaServer.NAMESPACE_URI];
    }

    /// <summary>The index of <see cref="TestOpcUaServer.NAMESPACE_URI"/> in the server's namespace table.</summary>
    public ushort TestNamespaceIndex => NamespaceIndexes[^1];

    public override void CreateAddressSpace(
        IDictionary<NodeId, IList<IReference>> externalReferences
    )
    {
        lock (Lock)
        {
            FolderState folder = new(null)
            {
                SymbolicName = FOLDER_NAME,
                NodeId = new NodeId(FOLDER_NAME, TestNamespaceIndex),
                BrowseName = new QualifiedName(FOLDER_NAME, TestNamespaceIndex),
                DisplayName = new LocalizedText(FOLDER_NAME),
                TypeDefinitionId = ObjectTypeIds.FolderType,
                EventNotifier = EventNotifiers.None,
            };
            folder.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
            AddExternalReference(
                ObjectIds.ObjectsFolder,
                ReferenceTypeIds.Organizes,
                false,
                folder.NodeId,
                externalReferences
            );

            foreach (TestVariable variable in _options.Variables)
            {
                AddVariable(folder, variable);
            }

            AddPredefinedNode(SystemContext, folder);
        }
    }

    /// <summary>
    /// Changes the value of a variable, as a device would; reads and subscriptions see the new value.
    /// </summary>
    public void SetValue(string name, Variant value, StatusCode? statusCode = null)
    {
        lock (Lock)
        {
            BaseDataVariableState variable = _variables[name];
            variable.Value = value;
            variable.StatusCode = statusCode ?? StatusCodes.Good;
            variable.Timestamp = DateTime.UtcNow;
            // Reports the change to the monitored items of the variable.
            variable.ClearChangeMasks(SystemContext, false);
        }
    }

    /// <summary>The number of sessions on the server.</summary>
    public int SessionCount => Server.SessionManager.GetSessions().Count;

    /// <summary>The number of subscriptions that data sources created, on all sessions of the server.</summary>
    /// <remarks>
    /// Every client session also has one subscription of its own, for the model change events it tracks
    /// (<c>WithModelChangeTracking</c> in <c>OpcUaClient</c>); those are not counted.
    /// </remarks>
    public int DataSourceSubscriptionCount =>
        Server.SubscriptionManager.GetSubscriptions().Count - SessionCount;

    private void AddVariable(FolderState folder, TestVariable definition)
    {
        BaseDataVariableState variable = new(folder)
        {
            SymbolicName = definition.Name,
            NodeId = new NodeId($"{FOLDER_NAME}.{definition.Name}", TestNamespaceIndex),
            BrowseName = new QualifiedName(definition.Name, TestNamespaceIndex),
            DisplayName = new LocalizedText(definition.Name),
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            DataType = definition.DataType,
            ValueRank = definition.ValueRank,
            AccessLevel = AccessLevels.CurrentReadOrWrite,
            UserAccessLevel = AccessLevels.CurrentReadOrWrite,
            Value = definition.InitialValue,
            StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow,
        };

        folder.AddChild(variable);
        _variables.Add(definition.Name, variable);
    }
}
