namespace AndRod.Solutions.Infrastructure.S7Plus.Values;

/// <summary>The outcome of reading one leaf tag: its value, or the status explaining why there is none.</summary>
internal sealed record LeafValue(bool IsSuccess, object? Value, string Status)
{
    public static LeafValue Ok(object? value) => new(true, Snapshot(value), "ok");

    public static LeafValue Bad(string status) => new(false, null, status);

    /// <summary>
    /// The read itself failed (it timed out, errored or did not return the tag), as opposed to the PLC reporting the
    /// tag bad (an item error, an unknown symbol): the value was not read at all.
    /// </summary>
    public bool IsReadFailure =>
        !IsSuccess && (Status is "timeout" or "not read" || Status.StartsWith("error:", StringComparison.Ordinal));

    /// <summary>Whether two reads of the same tag are the same: same status and equal values, arrays element by element.</summary>
    public static bool AreEqual(LeafValue a, LeafValue b) =>
        a.IsSuccess == b.IsSuccess && a.Status == b.Status && ValuesEqual(a.Value, b.Value);

    /// <summary>A copy of an array value, so the next read into the same tag cannot change it.</summary>
    private static object? Snapshot(object? value) => value is Array array ? array.Clone() : value;

    private static bool ValuesEqual(object? a, object? b) =>
        (a, b) switch
        {
            (null, null) => true,
            (null, _) or (_, null) => false,
            (Array x, Array y) => x.Length == y.Length
                && x.Cast<object?>().Zip(y.Cast<object?>()).All(pair => ValuesEqual(pair.First, pair.Second)),
            // Equals, not ==: NaN equals NaN, so a NaN that stays NaN is no change.
            _ => a.Equals(b),
        };
}
