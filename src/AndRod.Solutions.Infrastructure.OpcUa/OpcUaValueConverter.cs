using System.Text.Json;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// Converts OPC UA values to plain .NET values, so no OPC UA type leaves this project.
/// </summary>
/// <remarks>
/// The result is one of:
/// <list type="bullet">
///   <item><c>null</c>, <see cref="bool"/>, the numeric primitives, <see cref="string"/>, <see cref="Guid"/>,
///   <see cref="DateTime"/> (UTC) or <see cref="byte"/><c>[]</c>;</item>
///   <item>a one-dimensional array of these, or <see cref="object"/><c>[]</c> for mixed, structured or
///   multi-dimensional values (matrices become nested arrays);</item>
///   <item>a <see cref="Dictionary{TKey,TValue}"/> of field name to value for custom structures;</item>
///   <item>a <see cref="JsonElement"/> for standard OPC UA structures (e.g. <c>Range</c>) and structures
///   whose type is unknown.</item>
/// </list>
/// Identifiers and names (<c>NodeId</c>, <c>QualifiedName</c>) become their string form, e.g.
/// <c>ns=2;s=Machine1.Temperature</c>, localized text its text, and a status code its numeric code.
/// </remarks>
internal static class OpcUaValueConverter
{
    public static object? ToPlainValue(Variant value, IServiceMessageContext messageContext)
    {
        ArgumentNullException.ThrowIfNull(messageContext);

        // Legacy boxing returns plain arrays instead of ArrayOf<T>.
        return ToPlainValue(value.AsBoxedObject(Variant.BoxingBehavior.Legacy), messageContext);
    }

    private static object? ToPlainValue(object? value, IServiceMessageContext messageContext)
    {
        return value switch
        {
            null => null,
            _ when IsPlainType(value.GetType()) => value,
            byte[] bytes => bytes,
            Variant variant => ToPlainValue(variant, messageContext),
            DateTimeUtc dateTime => dateTime.IsNull
                ? null
                : DateTime.SpecifyKind(dateTime.ToDateTime(), DateTimeKind.Utc),
            Uuid uuid => uuid.Guid,
            LocalizedText text => text.Text,
            StatusCode statusCode => statusCode.Code,
            NodeId or ExpandedNodeId or QualifiedName => value.ToString(),
            Opc.Ua.XmlElement xml => xml.OuterXml,
            System.Xml.XmlElement xml => xml.OuterXml,
            DataValue dataValue => ToPlainValue(dataValue, messageContext),
            ExtensionObject extensionObject => ToPlainValue(extensionObject, messageContext),
            IEncodeable encodeable => ToPlainValue(encodeable, messageContext),
            Array array => ToPlainValue(array, messageContext),
            // Last resort, e.g. a diagnostic info: never hand out an OPC UA type.
            _ => value.ToString(),
        };
    }

    private static bool IsPlainType(Type type)
    {
        return type.IsPrimitive
            || type == typeof(string)
            || type == typeof(decimal)
            || type == typeof(Guid)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset);
    }

    private static object ToPlainValue(Array array, IServiceMessageContext messageContext)
    {
        if (array.Rank > 1)
        {
            return ToNestedArray(array, new int[array.Rank], 0, messageContext);
        }

        Type elementType = array.GetType().GetElementType()!;

        if (IsPlainType(elementType) || elementType == typeof(byte[]))
        {
            return array;
        }

        object?[] items = new object?[array.Length];

        for (int i = 0; i < items.Length; i++)
        {
            items[i] = ToPlainValue(array.GetValue(i), messageContext);
        }

        return items;
    }

    /// <summary>Turns a matrix, e.g. <c>int[2,3]</c>, into nested arrays: 2 arrays of 3 values.</summary>
    private static object?[] ToNestedArray(
        Array matrix,
        int[] indices,
        int dimension,
        IServiceMessageContext messageContext
    )
    {
        object?[] items = new object?[matrix.GetLength(dimension)];

        for (int i = 0; i < items.Length; i++)
        {
            indices[dimension] = i;
            items[i] =
                dimension == matrix.Rank - 1
                    ? ToPlainValue(matrix.GetValue(indices), messageContext)
                    : ToNestedArray(matrix, indices, dimension + 1, messageContext);
        }

        return items;
    }

    private static Dictionary<string, object?> ToPlainValue(
        DataValue dataValue,
        IServiceMessageContext messageContext
    )
    {
        return new Dictionary<string, object?>
        {
            ["Value"] = ToPlainValue(dataValue.WrappedValue, messageContext),
            ["StatusCode"] = dataValue.StatusCode.Code,
            ["SourceTimestamp"] = ToPlainValue(dataValue.SourceTimestamp, messageContext),
            ["ServerTimestamp"] = ToPlainValue(dataValue.ServerTimestamp, messageContext),
        };
    }

    private static object? ToPlainValue(
        ExtensionObject extensionObject,
        IServiceMessageContext messageContext
    )
    {
        if (extensionObject.IsNull)
        {
            return null;
        }

        if (extensionObject.TryGetValue(out IEncodeable? body, messageContext) && body is not null)
        {
            return ToPlainValue(body, messageContext);
        }

        // The type is unknown, so the body cannot be decoded: keep its type id and raw body as JSON.
        using JsonEncoder encoder = new(messageContext, JsonEncoderOptions.Verbose);
        encoder.WriteExtensionObject("Value", extensionObject);

        return ParseJson(encoder.CloseAndReturnText()).GetProperty("Value");
    }

    private static object ToPlainValue(IEncodeable encodeable, IServiceMessageContext messageContext)
    {
        // Custom structures, built by the complex type system from the server's type definitions.
        if (encodeable is IStructure structure)
        {
            IReadOnlyList<IStructureField> fields = structure.GetFields();
            Dictionary<string, object?> values = new(fields.Count);

            // Hot path: reading by index is ~40% faster than by name.
            for (int i = 0; i < fields.Count; i++)
            {
                if (fields[i].Name is { } name)
                {
                    values[name] = ToPlainValue(structure[i], messageContext);
                }
            }

            return values;
        }

        // Standard OPC UA structures, e.g. Range: {"Low":0,"High":100}.
        using JsonEncoder encoder = new(messageContext, JsonEncoderOptions.Verbose);
        encodeable.Encode(encoder);

        return ParseJson(encoder.CloseAndReturnText());
    }

    private static JsonElement ParseJson(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);

        return document.RootElement.Clone();
    }
}
