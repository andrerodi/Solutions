using System.Buffers.Binary;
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

    /// <summary>The variable of <see cref="TestOpcUaServerOptions.IncompleteStructure"/>.</summary>
    public const string POSITION_NAME = "Position";

    /// <summary>The variable of <see cref="TestOpcUaServerOptions.StructureWithMembers"/>.</summary>
    public const string MOTOR_NAME = "Motor";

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

    public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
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

            if (_options.IncompleteStructure)
            {
                AddIncompleteStructure(folder, externalReferences);
            }

            if (_options.StructureWithMembers)
            {
                AddStructureWithMembers(folder);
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
    public int DataSourceSubscriptionCount => Server.SubscriptionManager.GetSubscriptions().Count - SessionCount;

    /// <summary>See <see cref="TestOpcUaServerOptions.IncompleteStructure"/>.</summary>
    private void AddIncompleteStructure(FolderState folder, IDictionary<NodeId, IList<IReference>> externalReferences)
    {
        const string typeName = "PositionDataType";
        NodeId typeId = new(typeName, TestNamespaceIndex);
        NodeId encodingId = new($"{typeName}.DefaultBinary", TestNamespaceIndex);

        DataTypeState dataType = new()
        {
            SymbolicName = typeName,
            NodeId = typeId,
            BrowseName = new QualifiedName(typeName, TestNamespaceIndex),
            DisplayName = new LocalizedText(typeName),
            SuperTypeId = DataTypeIds.Structure,
            IsAbstract = false,
            // Without BaseDataType and DefaultEncodingId, which the client's type system requires.
            DataTypeDefinition = new ExtensionObject(
                new StructureDefinition
                {
                    StructureType = StructureType.Structure,
                    Fields =
                    [
                        new StructureField
                        {
                            Name = "X",
                            DataType = DataTypeIds.Double,
                            ValueRank = ValueRanks.Scalar,
                        },
                        new StructureField
                        {
                            Name = "Y",
                            DataType = DataTypeIds.Double,
                            ValueRank = ValueRanks.Scalar,
                        },
                    ],
                },
                copy: false
            ),
        };
        dataType.AddReference(ReferenceTypeIds.HasEncoding, false, encodingId);
        AddExternalReference(DataTypeIds.Structure, ReferenceTypeIds.HasSubtype, false, typeId, externalReferences);

        BaseObjectState encoding = new(null)
        {
            SymbolicName = "DefaultBinary",
            NodeId = encodingId,
            BrowseName = new QualifiedName(BrowseNames.DefaultBinary),
            DisplayName = new LocalizedText(BrowseNames.DefaultBinary),
            TypeDefinitionId = ObjectTypeIds.DataTypeEncodingType,
        };
        encoding.AddReference(ReferenceTypeIds.HasEncoding, true, typeId);

        AddPredefinedNode(SystemContext, dataType);
        AddPredefinedNode(SystemContext, encoding);

        // The binary encoding of { X = 1.5, Y = -2.5 }: the fields in order, as little-endian doubles.
        byte[] body = new byte[2 * sizeof(double)];
        BinaryPrimitives.WriteDoubleLittleEndian(body, 1.5);
        BinaryPrimitives.WriteDoubleLittleEndian(body.AsSpan(sizeof(double)), -2.5);

        AddVariable(
            folder,
            new TestVariable(POSITION_NAME, typeId, new ExtensionObject(encodingId, ByteString.From(body)))
        );
    }

    /// <summary>See <see cref="TestOpcUaServerOptions.StructureWithMembers"/>.</summary>
    private void AddStructureWithMembers(FolderState folder)
    {
        BaseDataVariableState motor = AddVariable(
            folder,
            new TestVariable(MOTOR_NAME, DataTypeIds.Structure, Variant.Null)
        );
        AddVariable(motor, $"{MOTOR_NAME}.Speed", new TestVariable("Speed", DataTypeIds.Double, 1200.0));
        AddVariable(motor, $"{MOTOR_NAME}.Running", new TestVariable("Running", DataTypeIds.Boolean, true));
        BaseDataVariableState diagnostics = AddVariable(
            motor,
            $"{MOTOR_NAME}.Diagnostics",
            new TestVariable("Diagnostics", DataTypeIds.String, "secret")
        );
        diagnostics.AccessLevel = AccessLevels.None;
        diagnostics.UserAccessLevel = AccessLevels.None;
    }

    private BaseDataVariableState AddVariable(FolderState folder, TestVariable definition)
    {
        return AddVariable(folder, definition.Name, definition);
    }

    /// <param name="key">The name to change its value by, and the node id below the folder.</param>
    private BaseDataVariableState AddVariable(BaseInstanceState parent, string key, TestVariable definition)
    {
        BaseDataVariableState variable = new(parent)
        {
            SymbolicName = definition.Name,
            NodeId = new NodeId($"{FOLDER_NAME}.{key}", TestNamespaceIndex),
            BrowseName = new QualifiedName(definition.Name, TestNamespaceIndex),
            DisplayName = new LocalizedText(definition.Name),
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
            ReferenceTypeId = parent is FolderState ? ReferenceTypeIds.Organizes : ReferenceTypeIds.HasComponent,
            DataType = definition.DataType,
            ValueRank = definition.ValueRank,
            AccessLevel = AccessLevels.CurrentReadOrWrite,
            UserAccessLevel = AccessLevels.CurrentReadOrWrite,
            Value = definition.InitialValue,
            StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow,
        };

        parent.AddChild(variable);
        _variables.Add(key, variable);

        return variable;
    }
}
