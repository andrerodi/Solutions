using AndRod.Solutions.Application.DataSources;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Plc;

/// <summary>
/// The PLC's symbol tree for browsing, built from the driver's symbol browser (<see cref="S7CommPlusSymbolBrowser"/>),
/// the same source <see cref="IS7PlusPlc.ResolveAsync"/> uses. So every path it returns is a path that resolves,
/// including names with dots, which the browser quotes (<c>"SC.EX.db_AlarmList".Value</c>). The driver's flat
/// symbol list is not used: it has these names unquoted, and roots such as <c>IArea</c> that the browser has not.
/// </summary>
internal static class S7PlusSymbolTree
{
    /// <summary>
    /// Walks the tree depth first, one data block after another (the browser caches one block interface at a time),
    /// and stops when it would go past <paramref name="maxNodes"/>.
    /// </summary>
    /// <param name="childrenOf">The children of a node, or the data blocks for <c>null</c>.</param>
    public static async Task<DataSourceBrowseResult> BuildAsync(
        Func<S7CommPlusBrowseNode?, CancellationToken, Task<IReadOnlyList<S7CommPlusBrowseNode>>> childrenOf,
        int maxNodes,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(childrenOf);

        int count = 0;
        bool truncated = false;
        List<DataSourceNode> roots = await LevelAsync(null);

        return new DataSourceBrowseResult(roots, truncated);

        async Task<List<DataSourceNode>> LevelAsync(S7CommPlusBrowseNode? parent)
        {
            List<DataSourceNode> nodes = [];

            foreach (S7CommPlusBrowseNode node in await childrenOf(parent, ct))
            {
                if (truncated)
                {
                    break;
                }

                if (count == maxNodes)
                {
                    truncated = true;
                    break;
                }

                count++;

                if (IsLeaf(node))
                {
                    nodes.Add(
                        new DataSourceNode(
                            node.SymbolPath,
                            node.Name,
                            DataSourceNodeKind.Variable,
                            node.NativeTypeName,
                            true,
                            []
                        )
                    );
                    continue;
                }

                List<DataSourceNode> children = node.HasChildren ? await LevelAsync(node) : [];
                nodes.Add(
                    new DataSourceNode(node.SymbolPath, node.Name, DataSourceNodeKind.Object, null, true, children)
                );
            }

            return nodes;
        }
    }

    /// <summary>
    /// Scalars and arrays of scalars are read as one tag; structures, arrays of structures and data blocks member by
    /// member. A structure or data block has <see cref="S7CommPlusBrowseNode.IsStructure"/>; an array of scalars has
    /// children (its elements) but is read whole.
    /// </summary>
    public static bool IsLeaf(S7CommPlusBrowseNode node) => !node.IsStructure && (!node.HasChildren || node.IsArray);
}
