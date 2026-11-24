using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Opc.Ua;
using Opc.Ua.Client.ModelChange;

namespace AndRod.Solutions.Infrastructure.OpcUa.Tests.Sessions;

public class OpcUaSessionTests
{
    private static ModelChangedEventArgs Changes(params ModelChange[] changes) =>
        new(changes, requiresFullCacheInvalidation: false, namespaceTableRefreshed: false);

    [Fact]
    public void IsStructuralChange_FullInvalidation_IsTrue()
    {
        Assert.True(OpcUaSession.IsStructuralChange(new ModelChangedEventArgs([], true, false)));
    }

    [Fact]
    public void IsStructuralChange_NamespaceTableRefreshed_IsTrue()
    {
        Assert.True(OpcUaSession.IsStructuralChange(new ModelChangedEventArgs([], false, true)));
    }

    [Fact]
    public void IsStructuralChange_DataTypeChangedInVerbMask_IsTrue()
    {
        ModelChangeVerb verb = ModelChangeVerb.ReferenceAdded | ModelChangeVerb.DataTypeChanged;

        Assert.True(
            OpcUaSession.IsStructuralChange(
                Changes(new ModelChange(verb, new NodeId("Machine1.State", 2), VariableTypeIds.BaseDataVariableType))
            )
        );
    }

    [Fact]
    public void IsStructuralChange_DataTypeEncodingAdded_IsTrue()
    {
        Assert.True(
            OpcUaSession.IsStructuralChange(
                Changes(
                    new ModelChange(ModelChangeVerb.NodeAdded, new NodeId(5001u, 2), ObjectTypeIds.DataTypeEncodingType)
                )
            )
        );
    }

    [Fact]
    public void IsStructuralChange_DataTypeNodeDeleted_IsTrue()
    {
        // DataType nodes have no type definition.
        Assert.True(
            OpcUaSession.IsStructuralChange(
                Changes(new ModelChange(ModelChangeVerb.NodeDeleted, new NodeId(3001u, 2), NodeId.Null))
            )
        );
    }

    [Fact]
    public void IsStructuralChange_VariableAdded_IsFalse()
    {
        Assert.False(
            OpcUaSession.IsStructuralChange(
                Changes(
                    new ModelChange(
                        ModelChangeVerb.NodeAdded,
                        new NodeId("Machine2.Speed", 2),
                        VariableTypeIds.BaseDataVariableType
                    ),
                    new ModelChange(ModelChangeVerb.ReferenceAdded, new NodeId("Machine2", 2), NodeId.Null)
                )
            )
        );
    }

    [Fact]
    public void IsStructuralChange_NoChanges_IsFalse()
    {
        Assert.False(OpcUaSession.IsStructuralChange(Changes()));
    }
}
