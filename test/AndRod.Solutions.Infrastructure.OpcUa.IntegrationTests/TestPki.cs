namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>
/// The certificate stores of the test run's server and clients, in a temporary directory that is deleted when
/// the test run ends.
/// </summary>
internal static class TestPki
{
    public static string Root { get; } =
        Path.Combine(Path.GetTempPath(), "androd-opcua-integration-tests", Guid.NewGuid().ToString("N"));

    public static void Delete()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing was created.
        }
    }
}
