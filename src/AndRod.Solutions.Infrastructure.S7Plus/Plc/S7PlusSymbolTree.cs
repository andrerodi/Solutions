using AndRod.Solutions.Application.DataSources;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Plc;

/// <summary>
/// Builds the browse tree of a PLC from the driver's flat symbol list (<c>S7CommPlusClient.BrowseAsync</c>), one
/// request instead of one per node.
/// </summary>
/// <remarks>
/// Each item is a readable symbol such as <c>DB1.Steps[0].Name</c>: data blocks, structures and arrays of structures
/// are the path prefixes. An element <c>Steps[0]</c> sits below an array node <c>Steps</c>, as the driver's symbol
/// browser shows it, so the paths match what <see cref="IS7PlusPlc.ResolveAsync"/> resolves. A primitive array is one
/// item, and one variable.
/// </remarks>
internal static class S7PlusSymbolTree
{
    public static DataSourceBrowseResult Build(IReadOnlyList<VarInfo> variables, int maxNodes)
    {
        ArgumentNullException.ThrowIfNull(variables);

        Builder root = new(string.Empty, string.Empty, null);
        Dictionary<string, Builder> byPath = new(StringComparer.Ordinal);
        int count = 0;
        bool truncated = false;

        foreach (VarInfo variable in variables)
        {
            if (string.IsNullOrEmpty(variable.Name))
            {
                continue;
            }

            if (!Add(variable))
            {
                truncated = true;
                break;
            }
        }

        return new DataSourceBrowseResult([.. root.Children.Select(node => node.ToNode())], truncated);

        // Adds the variable and the nodes above it; false when that would go past maxNodes.
        bool Add(VarInfo variable)
        {
            List<string> segments = Split(variable.Name);
            Builder parent = root;

            for (int i = 0; i < segments.Count; i++)
            {
                string segment = segments[i];
                string? dataType = i == segments.Count - 1 ? DataTypeOf(variable) : null;
                string path = parent == root ? segment : parent.Path + "." + segment;
                int bracket = segment.IndexOf('[', StringComparison.Ordinal);

                // An array element such as Steps[0]: first the array Steps, then the element below it, which keeps
                // its own path DB1.Steps[0] and name Steps[0], as the driver's symbol browser shows it.
                if (bracket > 0 && !segment.StartsWith('"'))
                {
                    string arrayPath = path[..^(segment.Length - bracket)];

                    if (!Child(ref parent, arrayPath, segment[..bracket], dataType: null))
                    {
                        return false;
                    }
                }

                if (!Child(ref parent, path, segment, dataType))
                {
                    return false;
                }
            }

            return true;
        }

        // Moves parent to the node at path, creating it below parent if needed.
        bool Child(ref Builder parent, string path, string segment, string? dataType)
        {
            if (byPath.TryGetValue(path, out Builder? existing))
            {
                parent = existing;
                return true;
            }

            if (count == maxNodes)
            {
                return false;
            }

            Builder child = new(path, Unquote(segment), dataType);
            parent.Children.Add(child);
            byPath[path] = child;
            count++;
            parent = child;

            return true;
        }
    }

    /// <summary>The type to show for a variable, e.g. <c>Real</c> or <c>Int[]</c>.</summary>
    private static string DataTypeOf(VarInfo variable)
    {
        string name = variable.Softdatatype == Softdatatype.S7COMMP_SOFTDATATYPE_BBOOL
            // Bool in an optimized block; TIA calls it Bool.
            ? "Bool"
            : Softdatatype.Types.GetValueOrDefault(variable.Softdatatype) ?? $"0x{variable.Softdatatype:X}";

        return variable.ArrayElementCount > 0 ? name + "[]" : name;
    }

    /// <summary>Splits a symbol path at the dots outside double quotes.</summary>
    private static List<string> Split(string path)
    {
        List<string> segments = [];
        int start = 0;
        bool quoted = false;

        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] == '"')
            {
                quoted = !quoted;
            }
            else if (path[i] == '.' && !quoted)
            {
                segments.Add(path[start..i]);
                start = i + 1;
            }
        }

        segments.Add(path[start..]);

        return segments;
    }

    private static string Unquote(string segment) =>
        segment.Length >= 2 && segment[0] == '"' && segment[^1] == '"' ? segment[1..^1] : segment;

    private sealed class Builder(string path, string name, string? dataType)
    {
        public string Path { get; } = path;

        public string? DataType { get; set; } = dataType;

        public List<Builder> Children { get; } = [];

        public DataSourceNode ToNode() =>
            new(
                Path,
                name,
                // A node with a type of its own was a browse item: a leaf. The rest are containers.
                DataType is null ? DataSourceNodeKind.Object : DataSourceNodeKind.Variable,
                DataType,
                IsSelectable: true,
                [.. Children.Select(child => child.ToNode())]
            );
    }
}
