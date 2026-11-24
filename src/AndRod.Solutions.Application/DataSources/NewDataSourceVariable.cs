namespace AndRod.Solutions.Application.DataSources;

/// <summary>
/// A variable to add, see <see cref="AddOpcUaDataSourceVariables.AddOpcUaDataSourceVariablesCommand"/> and
/// <see cref="AddS7PlusDataSourceVariables.AddS7PlusDataSourceVariablesCommand"/>.
/// </summary>
/// <param name="Path">
/// What to read: for OPC UA the node id, e.g. <c>ns=3;s="DB1"."Motor"</c>; for S7comm-Plus the symbol path, e.g.
/// <c>dbD_Recipe.Recipe.Steps[0]</c>.
/// </param>
/// <param name="Name">
/// A human readable name, e.g. the node's display name <c>Motor</c>; <c>null</c> to derive it from
/// <paramref name="Path"/>, see <see cref="Domain.DataSources.OpcUa.OpcUaDataSourceVariable.NameOf"/> and
/// <see cref="Domain.DataSources.S7Plus.S7PlusDataSourceVariable.NameOf"/>.
/// </param>
public sealed record NewDataSourceVariable(string Path, string? Name = null);
