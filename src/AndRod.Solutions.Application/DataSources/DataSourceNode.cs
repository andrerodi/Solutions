namespace AndRod.Solutions.Application.DataSources;

/// <summary>What a <see cref="DataSourceNode"/> is.</summary>
public enum DataSourceNodeKind
{
    /// <summary>
    /// A folder or object, e.g. a PLC, a data block or a structure whose members the server exposes as nodes.
    /// Selecting it reads all variables below it as one structured value.
    /// </summary>
    Object,

    /// <summary>A variable with a value of its own, which may be a structure, and may have child variables.</summary>
    Variable,
}

/// <summary>
/// A node in the address space of a data source, as returned by <see cref="IDataSourceConnector.BrowseAsync"/>,
/// so a user can pick the variables of the source.
/// </summary>
/// <param name="Path">
/// The path to store as <c>DataSourceVariable.Path</c> when the node is selected, e.g. <c>ns=3;s="DB1"."Motor"</c>.
/// </param>
/// <param name="Name">The name to show, e.g. <c>Motor</c>.</param>
/// <param name="Kind">Whether it is an object or a variable.</param>
/// <param name="DataType">
/// The data type of a variable, e.g. <c>Double</c>, <c>Real[]</c> or <c>MotorDataType</c>; <c>null</c> for objects
/// and if unknown.
/// </param>
/// <param name="IsSelectable">
/// Whether it can be used as a variable of the data source: objects always, variables if the user may read them.
/// </param>
/// <param name="Children">The nodes below it: members of an object or structure, and properties.</param>
public sealed record DataSourceNode(
    string Path,
    string Name,
    DataSourceNodeKind Kind,
    string? DataType,
    bool IsSelectable,
    IReadOnlyList<DataSourceNode> Children
);

/// <summary>The address space of a data source, see <see cref="IDataSourceConnector.BrowseAsync"/>.</summary>
/// <param name="Nodes">The top-level nodes, each with its children.</param>
/// <param name="IsTruncated">
/// Whether the address space was larger than the browse returns, so some nodes are missing.
/// </param>
public sealed record DataSourceBrowseResult(IReadOnlyList<DataSourceNode> Nodes, bool IsTruncated);
