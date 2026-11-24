using System.Diagnostics;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using AndRod.Solutions.Infrastructure.S7Plus.Values;

namespace AndRod.Solutions.Infrastructure.S7Plus.IntegrationTests;

/// <summary><see cref="DriverS7PlusPlc"/> against the real PLC, read-only.</summary>
public sealed class PlcTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Resolve_Structure_HasLeaves()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();

        S7PlusNode? node = await plc.ResolveAsync("dbD_GlobalSettings", Ct);

        Assert.NotNull(node);
        Assert.Equal(S7PlusNodeKind.Structure, node.Kind);
        Assert.Contains("dbD_GlobalSettings.LifeBit", node.LeafPaths());
        S7PlusNode lifeBit = Assert.Single(node.Children, child => child.Name == "LifeBit");
        Assert.Equal(S7PlusNodeKind.Leaf, lifeBit.Kind);
    }

    [Fact]
    public async Task Resolve_ArrayOfStructures_ElementsInOrder()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();

        S7PlusNode? steps = await plc.ResolveAsync("dbD_Recipe.Recipe.Response.Process.Steps", Ct);

        Assert.NotNull(steps);
        Assert.Equal(S7PlusNodeKind.ArrayOfStructures, steps.Kind);
        Assert.Equal("Steps[0]", steps.Children[0].Name);
        Assert.Equal("dbD_Recipe.Recipe.Response.Process.Steps[0]", steps.Children[0].SymbolPath);
    }

    [Fact]
    public async Task Resolve_Leaf_IsLeaf()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();

        S7PlusNode? node = await plc.ResolveAsync("dbD_GlobalSettings.LifeBit", Ct);

        Assert.NotNull(node);
        Assert.Equal(
            ("LifeBit", "dbD_GlobalSettings.LifeBit", S7PlusNodeKind.Leaf),
            (node.Name, node.SymbolPath, node.Kind)
        );
        Assert.Empty(node.Children);
    }

    [Fact]
    public async Task Resolve_Unknown_ReturnsNull()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();

        Assert.Null(await plc.ResolveAsync("dbD_DoesNotExist", Ct));
        Assert.Null(await plc.ResolveAsync("dbD_GlobalSettings.NoSuchMember", Ct));
    }

    [Fact]
    public async Task Read_1500Leaves_TwoChunksAllSuccess()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();
        S7PlusNode? recipe = await plc.ResolveAsync("dbD_Recipe.Recipe", Ct);
        Assert.NotNull(recipe);
        string[] leaves = [.. recipe.LeafPaths().Take(1_500)];
        Assert.Equal(1_500, leaves.Length);
        Stopwatch resolving = Stopwatch.StartNew();
        Assert.Empty(await plc.ResolveTagsAsync(leaves, Ct));
        output.WriteLine($"Resolved {leaves.Length} tags in {resolving.ElapsedMilliseconds} ms.");

        Stopwatch stopwatch = Stopwatch.StartNew();
        IReadOnlyDictionary<string, LeafValue> values = await plc.ReadAsync(leaves, Ct);
        output.WriteLine($"Read {leaves.Length} leaves in {stopwatch.ElapsedMilliseconds} ms.");

        Assert.Equal(leaves.Length, values.Count);
        Assert.All(leaves, leaf => Assert.True(values[leaf].IsSuccess, $"{leaf}: {values[leaf].Status}"));
    }

    [Fact]
    public async Task Read_UnknownPath_IsBad()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();
        string[] paths = ["dbD_GlobalSettings.LifeBit", "dbD_GlobalSettings.NoSuchMember"];

        Assert.Equal(["dbD_GlobalSettings.NoSuchMember"], await plc.ResolveTagsAsync(paths, Ct));
        IReadOnlyDictionary<string, LeafValue> values = await plc.ReadAsync(paths, Ct);

        Assert.True(values["dbD_GlobalSettings.LifeBit"].IsSuccess);
        Assert.IsType<bool>(values["dbD_GlobalSettings.LifeBit"].Value);
        Assert.Equal(LeafValue.Bad("unknown symbol"), values["dbD_GlobalSettings.NoSuchMember"]);
    }

    [Fact]
    public async Task ProgramMarker_IsStableAcrossCalls()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();

        string first = await plc.GetProgramMarkerAsync(Ct);
        List<long> durations = [];

        for (int i = 0; i < 5; i++)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            Assert.Equal(first, await plc.GetProgramMarkerAsync(Ct));
            durations.Add(stopwatch.ElapsedMilliseconds);
        }

        Assert.False(string.IsNullOrEmpty(first));
        output.WriteLine(
            $"GetProgramMarkerAsync: {string.Join(", ", durations)} ms (avg {durations.Average():0}, max {durations.Max()})."
        );
    }

    [Fact]
    public async Task IsRunning_True()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();

        Assert.True(await plc.IsRunningAsync(Ct));
        Assert.True(plc.IsConnected);
    }

    [Fact]
    public async Task InvalidateSymbols_ThenResolveAndRead_StillWorks()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();
        string[] lifeBit = ["dbD_GlobalSettings.LifeBit"];
        await plc.ResolveTagsAsync(lifeBit, Ct);
        Assert.True((await plc.ReadAsync(lifeBit, Ct))[lifeBit[0]].IsSuccess);

        await plc.InvalidateSymbolsAsync(Ct);

        // Invalidated: not read until resolved again.
        Assert.Equal(LeafValue.Bad("unknown symbol"), (await plc.ReadAsync(lifeBit, Ct))[lifeBit[0]]);
        Assert.NotNull(await plc.ResolveAsync("dbD_GlobalSettings", Ct));
        Assert.Empty(await plc.ResolveTagsAsync(lifeBit, Ct));
        Assert.True((await plc.ReadAsync(lifeBit, Ct))[lifeBit[0]].IsSuccess);
    }

    [Fact]
    public async Task Browse_ReturnsDataBlocks()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();

        Stopwatch stopwatch = Stopwatch.StartNew();
        DataSourceBrowseResult result = await plc.BrowseAsync(maxNodes: 200_000, Ct);
        output.WriteLine($"Browsed {result.Nodes.Count} data blocks in {stopwatch.ElapsedMilliseconds} ms.");

        Assert.False(result.IsTruncated);
        DataSourceNode settings = Assert.Single(result.Nodes, node => node.Name == "dbD_GlobalSettings");
        Assert.Equal(DataSourceNodeKind.Object, settings.Kind);
        DataSourceNode lifeBit = Assert.Single(settings.Children, node => node.Name == "LifeBit");
        Assert.Equal(
            ("dbD_GlobalSettings.LifeBit", DataSourceNodeKind.Variable, "Bool"),
            (lifeBit.Path, lifeBit.Kind, lifeBit.DataType)
        );
        Assert.Contains(result.Nodes, node => node.Name == "dbD_Recipe");

        Assert.DoesNotContain(result.Nodes, node =>
            node.Name is "IArea" or "QArea" or "MArea" or "S7Timers" or "S7Counters"
        );

        DataSourceBrowseResult small = await plc.BrowseAsync(maxNodes: 10, Ct);
        Assert.True(small.IsTruncated);
    }

    [Fact]
    public async Task Browse_SelectablePaths_Resolve()
    {
        await using DriverS7PlusPlc plc = await TestPlc.ConnectAsync();
        DataSourceBrowseResult result = await plc.BrowseAsync(maxNodes: 200_000, Ct);
        List<DataSourceNode> all = [.. result.Nodes.SelectMany(Flatten)];
        // Every data block, every 500th node below them (structures, array elements, leaves), and the last node.
        DataSourceNode[] sample = [.. result.Nodes, .. all.Where((_, i) => i % 500 == 0), all[^1]];
        output.WriteLine($"Resolving {sample.Length} of {all.Count} browsed paths.");

        // A fresh PLC, so resolving does not reuse what browsing cached.
        await using DriverS7PlusPlc fresh = await TestPlc.ConnectAsync();

        foreach (DataSourceNode node in sample.Where(node => node.IsSelectable))
        {
            S7PlusNode? resolved = await fresh.ResolveAsync(node.Path, Ct);

            Assert.True(resolved is not null, $"{node.Path} does not resolve");
            Assert.Equal(node.Kind == DataSourceNodeKind.Variable, resolved.Kind == S7PlusNodeKind.Leaf);
        }

        static IEnumerable<DataSourceNode> Flatten(DataSourceNode node) =>
            node.Children.SelectMany(Flatten).Prepend(node);
    }
}
