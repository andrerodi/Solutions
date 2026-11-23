namespace AndRod.Solutions.Domain.DataSources.S7Plus;

/// <summary>
/// Represents an S7comm-Plus variable in the domain model. Its path is the symbolic tag path,
/// e.g. <c>dbD_Recipe.Recipe.Steps[0]</c>.
/// </summary>
public sealed class S7PlusDataSourceVariable : DataSourceVariable
{
    private S7PlusDataSourceVariable() { } // EF

    private S7PlusDataSourceVariable(string path, string name)
        : base(path, name) { }

    /// <summary>
    /// Creates a new instance of <see cref="S7PlusDataSourceVariable"/> with the specified path.
    /// </summary>
    /// <param name="path">The symbolic tag path of the variable.</param>
    /// <param name="name">
    /// The human readable name. If <c>null</c> or blank, the last segment of <paramref name="path"/> is used,
    /// see <see cref="NameOf"/>.
    /// </param>
    public static S7PlusDataSourceVariable Create(string path, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(path);

        return new S7PlusDataSourceVariable(
            path,
            string.IsNullOrWhiteSpace(name) ? NameOf(path) : name.Trim()
        );
    }

    /// <summary>
    /// The last segment of a tag path: the text after the last <c>.</c> outside square brackets, e.g.
    /// <c>Steps[0]</c> for <c>dbD_Recipe.Recipe.Steps[0]</c>. Returns <paramref name="path"/> as is if it has
    /// no such segment.
    /// </summary>
    public static string NameOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        int depth = 0;
        int lastDot = -1;
        for (int i = 0; i < path.Length; i++)
        {
            switch (path[i])
            {
                case '[':
                    depth++;
                    break;
                case ']' when depth > 0:
                    depth--;
                    break;
                case '.' when depth == 0:
                    lastDot = i;
                    break;
            }
        }

        string segment = path[(lastDot + 1)..];
        return string.IsNullOrWhiteSpace(segment) ? path : segment;
    }
}
