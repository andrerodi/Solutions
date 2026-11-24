using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using NSubstitute;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.Tests.Sessions;

public class CompletingComplexTypeResolverTests
{
    private static readonly NodeId PositionType = new("PositionDataType", 2);
    private static readonly NodeId PositionBinaryEncoding = new("PositionDataType.DefaultBinary", 2);

    private readonly IComplexTypeResolver _inner = Substitute.For<IComplexTypeResolver>();
    private readonly CompletingComplexTypeResolver _resolver;

    public CompletingComplexTypeResolverTests()
    {
        _inner.NamespaceUris.Returns(new NamespaceTable(["http://opcfoundation.org/UA/", "urn:server", "urn:types"]));
        _inner.FindSuperTypeAsync(PositionType, Arg.Any<CancellationToken>()).Returns(DataTypeIds.Structure);
        _inner
            .BrowseForEncodingsAsync(
                Arg.Is<ExpandedNodeId>(id => id == PositionType),
                Arg.Is<string[]>(e => e.SequenceEqual(new[] { BrowseNames.DefaultBinary })),
                Arg.Any<CancellationToken>()
            )
            .Returns(([PositionBinaryEncoding], PositionBinaryEncoding, ExpandedNodeId.Null));

        _resolver = new CompletingComplexTypeResolver(_inner);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StructureDefinition Position(NodeId baseDataType, NodeId defaultEncodingId)
    {
        return new StructureDefinition
        {
            BaseDataType = baseDataType,
            DefaultEncodingId = defaultEncodingId,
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
        };
    }

    private static DataTypeNode DataType(NodeId id, IEncodeable definition)
    {
        return new DataTypeNode { NodeId = id, DataTypeDefinition = new ExtensionObject(definition, copy: false) };
    }

    private void InnerLoads(params INode[] nodes)
    {
        _inner
            .LoadDataTypesAsync(
                Arg.Any<ExpandedNodeId>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(new ArrayOf<INode>(nodes));
    }

    private static StructureDefinition DefinitionOf(INode node)
    {
        Assert.True(
            Assert.IsType<DataTypeNode>(node).DataTypeDefinition.TryGetValue(out StructureDefinition? definition)
        );

        return Assert.IsType<StructureDefinition>(definition);
    }

    [Fact]
    public async Task LoadDataTypesAsync_DefinitionWithoutBaseTypeAndEncoding_FillsThemFromAddressSpace()
    {
        InnerLoads(DataType(PositionType, Position(NodeId.Null, NodeId.Null)));

        ArrayOf<INode> nodes = await _resolver.LoadDataTypesAsync(DataTypeIds.Structure, ct: Ct);

        StructureDefinition definition = DefinitionOf(Assert.Single(nodes.ToArray()!));
        Assert.Equal(DataTypeIds.Structure, definition.BaseDataType);
        Assert.Equal(PositionBinaryEncoding, definition.DefaultEncodingId);
        Assert.Equal(["X", "Y"], definition.Fields.ToArray()!.Select(f => f.Name));
    }

    [Fact]
    public async Task LoadDataTypesAsync_CompleteDefinition_IsUnchangedWithoutBrowsing()
    {
        NodeId serverEncoding = new("ServerChosenEncoding", 2);
        InnerLoads(DataType(PositionType, Position(DataTypeIds.Structure, serverEncoding)));

        ArrayOf<INode> nodes = await _resolver.LoadDataTypesAsync(DataTypeIds.Structure, ct: Ct);

        Assert.Equal(serverEncoding, DefinitionOf(Assert.Single(nodes.ToArray()!)).DefaultEncodingId);
        await _inner.DidNotReceiveWithAnyArgs().FindSuperTypeAsync(default, default);
        await _inner.DidNotReceiveWithAnyArgs().BrowseForEncodingsAsync(default(ExpandedNodeId), default!, default);
    }

    [Fact]
    public async Task LoadDataTypesAsync_OnlyEncodingMissing_KeepsServerBaseType()
    {
        NodeId baseType = new("BasePositionDataType", 2);
        InnerLoads(DataType(PositionType, Position(baseType, NodeId.Null)));

        ArrayOf<INode> nodes = await _resolver.LoadDataTypesAsync(DataTypeIds.Structure, ct: Ct);

        StructureDefinition definition = DefinitionOf(Assert.Single(nodes.ToArray()!));
        Assert.Equal(baseType, definition.BaseDataType);
        Assert.Equal(PositionBinaryEncoding, definition.DefaultEncodingId);
        await _inner.DidNotReceiveWithAnyArgs().FindSuperTypeAsync(default, default);
    }

    [Fact]
    public async Task LoadDataTypesAsync_NoBinaryEncoding_LeavesEncodingEmpty()
    {
        NodeId withoutEncoding = new("NoEncodingDataType", 2);
        _inner
            .BrowseForEncodingsAsync(
                Arg.Is<ExpandedNodeId>(id => id == withoutEncoding),
                Arg.Any<string[]>(),
                Arg.Any<CancellationToken>()
            )
            .Returns((new ArrayOf<NodeId>(Array.Empty<NodeId>()), ExpandedNodeId.Null, ExpandedNodeId.Null));
        InnerLoads(DataType(withoutEncoding, Position(DataTypeIds.Structure, NodeId.Null)));

        ArrayOf<INode> nodes = await _resolver.LoadDataTypesAsync(DataTypeIds.Structure, ct: Ct);

        // Still incomplete, so the type system skips it as before instead of registering a wrong encoding.
        Assert.True(DefinitionOf(Assert.Single(nodes.ToArray()!)).DefaultEncodingId.IsNull);
    }

    [Fact]
    public async Task LoadDataTypesAsync_EnumDefinition_IsUnchanged()
    {
        EnumDefinition enumDefinition = new() { Fields = [new EnumField { Name = "Off", Value = 0 }] };
        InnerLoads(DataType(new NodeId("HeaterState", 2), enumDefinition));

        ArrayOf<INode> nodes = await _resolver.LoadDataTypesAsync(DataTypeIds.Enumeration, ct: Ct);

        Assert.True(
            Assert
                .IsType<DataTypeNode>(Assert.Single(nodes.ToArray()!))
                .DataTypeDefinition.TryGetValue(out EnumDefinition? loaded)
        );
        Assert.Same(enumDefinition, loaded);
        await _inner.DidNotReceiveWithAnyArgs().FindSuperTypeAsync(default, default);
    }

    [Fact]
    public async Task FindAsync_IncompleteDefinition_FillsIt()
    {
        _inner
            .FindAsync(Arg.Is<ExpandedNodeId>(id => id == PositionType), Arg.Any<CancellationToken>())
            .Returns(DataType(PositionType, Position(NodeId.Null, NodeId.Null)));

        INode? node = await _resolver.FindAsync(PositionType, Ct);

        StructureDefinition definition = DefinitionOf(Assert.IsType<DataTypeNode>(node));
        Assert.Equal(DataTypeIds.Structure, definition.BaseDataType);
        Assert.Equal(PositionBinaryEncoding, definition.DefaultEncodingId);
    }
}
