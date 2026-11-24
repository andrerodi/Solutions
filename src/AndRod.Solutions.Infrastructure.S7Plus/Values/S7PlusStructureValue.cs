using AndRod.Solutions.Domain.DataPoints;

namespace AndRod.Solutions.Infrastructure.S7Plus.Values;

/// <summary>Assembles the value of a selected variable from its leaf reads, like the OPC UA connector does for structures.</summary>
internal static class S7PlusStructureValue
{
    /// <summary>
    /// A leaf is its value, a structure a nested dictionary by field name, an array of structures a list.
    /// A leaf that failed (or is missing from <paramref name="values"/>) is null in the value and makes the quality Bad;
    /// the other leaves keep their values.
    /// </summary>
    public static (object? Value, DataQuality Quality) Build(
        S7PlusNode node,
        IReadOnlyDictionary<string, LeafValue> values
    )
    {
        bool allGood = true;
        object? value = Assemble(node, values, ref allGood);

        return (value, allGood ? DataQuality.Good : DataQuality.Bad);
    }

    private static object? Assemble(S7PlusNode node, IReadOnlyDictionary<string, LeafValue> values, ref bool allGood)
    {
        switch (node.Kind)
        {
            case S7PlusNodeKind.Leaf:
                if (values.TryGetValue(node.SymbolPath, out LeafValue? leaf) && leaf.IsSuccess)
                {
                    return leaf.Value;
                }

                allGood = false;
                return null;

            case S7PlusNodeKind.ArrayOfStructures:
                List<object?> elements = new(node.Children.Count);

                foreach (S7PlusNode child in node.Children)
                {
                    elements.Add(Assemble(child, values, ref allGood));
                }

                return elements;

            default:
                Dictionary<string, object?> fields = new(node.Children.Count, StringComparer.Ordinal);

                foreach (S7PlusNode child in node.Children)
                {
                    fields[child.Name] = Assemble(child, values, ref allGood);
                }

                return fields;
        }
    }
}
