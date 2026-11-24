// Connects to a Siemens S7-1200/1500 over S7comm-Plus (DotNetProjects.S7CommPlusDriver), shows the CPU info,
// and lets you browse the data blocks level by level, select tags and read or watch the selection.
// The tool never writes to the PLC: the driver's write gate stays closed.
//
// Usage:
//   dotnet run --project tools/AndRod.Solutions.S7PlusBrowse -- <address>
//
// Example:
//   dotnet run --project tools/AndRod.Solutions.S7PlusBrowse -- 192.168.0.10
//
// Navigation: arrow keys and Enter; type to search the current level. Opening a node browses its children;
// "Select" adds a tag to the selection, "Read selection" reads all selected tags. A selected structure (or array
// of structures, or a whole data block) is read member by member and shown as one nested value, as the OPC UA
// connector delivers structures. "Watch selection" polls the selection and prints only what changed, the way OPC UA
// monitored items report: every value once, then a tag when it changed and a structure when one of its members did.
//
// Without a terminal, e.g. from a script:
//   <address> --list [path]       prints the children of path (the data blocks without one) and exits
//   <address> --read <path>...    reads the given paths once, like "Read selection", and exits
//   <address> --watch <ms|auto> <path>...
//                                 polls the paths like "Watch selection" and prints only changes until Ctrl+C;
//                                 auto uses the shortest safe interval measured on the first read
//
// Login and security come from environment variables:
//   S7_PASSWORD  PLC access-protection password; empty or unset means no legitimation
//   S7_USER      user name for user-based access protection (default: none)
//   S7_SECURITY  Auto, Tls or LegacyChallenge (default: Auto = TLS first, then the pre-TIA-V17 legacy handshake)
//   S7_LOGLEVEL  driver log level, e.g. Debug or Warning (default: Warning)
//   S7_PIPELINE  requests in flight per connection, 1-16 (default: 1)
//   S7_READERS   connections reading chunks in parallel, 1-8 (default: 1)

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using S7CommPlusDriver;
using S7CommPlusDriver.ClientApi;
using Spectre.Console;

if (
    args.Length == 0
    || string.IsNullOrWhiteSpace(args[0])
    || (args.Length > 1 && args[1] is not ("--list" or "--read" or "--watch"))
    || (args is [_, "--read"] or [_, "--list", _, _, ..])
    || (args is [_, "--watch", ..] && (args.Length < 4 || (args[2] != "auto" && !int.TryParse(args[2], out _))))
)
{
    Console.Error.WriteLine("Usage: <address> [--list [path] | --read <path>... | --watch <ms|auto> <path>...]");
    Console.Error.WriteLine("  e.g. 192.168.0.10");
    Console.Error.WriteLine("       192.168.0.10 --list \"Data\"");
    Console.Error.WriteLine("       192.168.0.10 --read \"Data.Motor\" \"Data.Counter\"");
    Console.Error.WriteLine("       192.168.0.10 --watch 500 \"Data.Motor\"");
    return 1;
}

string address = args[0];
string password = Environment.GetEnvironmentVariable("S7_PASSWORD") ?? string.Empty;
string userName = Environment.GetEnvironmentVariable("S7_USER") ?? string.Empty;
S7CommPlusSecurityMode securityMode = Enum.TryParse(
    Environment.GetEnvironmentVariable("S7_SECURITY"),
    ignoreCase: true,
    out S7CommPlusSecurityMode mode
)
    ? mode
    : S7CommPlusSecurityMode.Auto;
LogLevel logLevel = Enum.TryParse(
    Environment.GetEnvironmentVariable("S7_LOGLEVEL"),
    ignoreCase: true,
    out LogLevel parsedLevel
)
    ? parsedLevel
    : LogLevel.Warning;

// Overlapping requests on one connection (driver ReadPipelineDepth, 1-16).
int pipelineDepth = int.TryParse(Environment.GetEnvironmentVariable("S7_PIPELINE"), out int depth)
    ? Math.Clamp(depth, 1, 16)
    : 1;

// Connections that read chunks in parallel; each takes a connection resource of the PLC.
int readerCount = int.TryParse(Environment.GetEnvironmentVariable("S7_READERS"), out int readers)
    ? Math.Clamp(readers, 1, 8)
    : 1;

using ILoggerFactory loggerFactory = LoggerFactory.Create(logging =>
    logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(logLevel)
);

S7CommPlusClientOptions CreateOptions() =>
    new()
    {
        Address = address,
        SecurityMode = securityMode,
        Password = password,
        Username = userName,
        // Read-only tool: never write to a PLC we do not own the program of.
        WriteEnabled = false,
        ReadPipelineDepth = pipelineDepth,
        Logger = loggerFactory.CreateLogger("S7CommPlus"),
    };

S7CommPlusClientOptions options = CreateOptions();
await using S7CommPlusClient client = new(options);

// The extra connections for S7_READERS > 1, opened on the first read.
List<S7CommPlusClient> extraReaders = [];

AnsiConsole.MarkupLine(
    $"Connecting to [blue]{Markup.Escape(address)}[/] (security: {securityMode}, "
        + $"password: {(password.Length == 0 ? "none" : "set")})..."
);

try
{
    await AnsiConsole.Status().StartAsync("Connecting...", _ => client.ConnectAsync());
}
catch (Exception exception)
{
    AnsiConsole.MarkupLine($"[red]Connect failed:[/] {Markup.Escape(Describe(exception))}");
    return 2;
}

await ShowCpuInfoAsync();

S7CommPlusSymbolBrowser browser = new(client);

// Selected tags by symbol path, in the order they were selected.
List<S7CommPlusBrowseNode> selection = [];

// The open nodes from the data block list down; empty at the top.
Stack<S7CommPlusBrowseNode> open = new();

// Browsed children per symbol path ("" for the data block list), so going up does not ask the PLC again.
Dictionary<string, IReadOnlyList<S7CommPlusBrowseNode>> children = [];

if (args.Length > 1)
{
    return args[1] == "--watch"
        ? await RunScriptedAsync(
            args[1],
            args[3..],
            args[2] == "auto" ? null : TimeSpan.FromMilliseconds(int.Parse(args[2]))
        )
        : await RunScriptedAsync(args[1], args[2..], null);
}

while (true)
{
    open.TryPeek(out S7CommPlusBrowseNode? current);
    IReadOnlyList<S7CommPlusBrowseNode>? level = await ChildrenAsync(current);

    if (level is null)
    {
        // Browsing this node failed; stay where we were.
        if (current is null)
        {
            return 3;
        }

        open.Pop();
        continue;
    }

    MenuItem choice = AnsiConsole.Prompt(
        new SelectionPrompt<MenuItem>()
            .Title(Title())
            .PageSize(20)
            .EnableSearch()
            // Plain text, escaped: search highlighting breaks markup in the labels.
            .UseConverter(item => Markup.Escape(item.Label))
            .AddChoices(MainMenu(current, level))
    );

    switch (choice.Action)
    {
        case MenuAction.Open:
            open.Push(choice.Node!);
            break;
        case MenuAction.Up:
            open.Pop();
            break;
        case MenuAction.Details:
            ShowDetails(choice.Node!);
            break;
        case MenuAction.ToggleSelection:
            ToggleSelection(choice.Node!);
            break;
        case MenuAction.ShowSelection:
            ShowSelection();
            break;
        case MenuAction.ReadSelection:
            await ReadSelectionAsync();
            break;
        case MenuAction.WatchSelection:
            await WatchSelectionAsync(interval: null);
            break;
        case MenuAction.CpuInfo:
            await ShowCpuInfoAsync();
            break;
        case MenuAction.Refresh:
            browser.ClearCache();
            children.Clear();
            open.Clear();
            break;
        case MenuAction.Quit:
            AnsiConsole.MarkupLine("Disconnecting...");
            await DisconnectAllAsync();
            return 0;
    }
}

async Task<IReadOnlyList<S7CommPlusBrowseNode>?> ChildrenAsync(S7CommPlusBrowseNode? node)
{
    if (children.TryGetValue(node?.SymbolPath ?? string.Empty, out IReadOnlyList<S7CommPlusBrowseNode>? cached))
    {
        return cached;
    }

    try
    {
        DateTimeOffset started = DateTimeOffset.UtcNow;
        IReadOnlyList<S7CommPlusBrowseNode> browsed = await AnsiConsole
            .Status()
            .StartAsync(node is null ? "Browsing the data blocks..." : $"Browsing {node.Name}...", _ =>
                BrowseCachedAsync(node)
            );

        AnsiConsole.MarkupLine(
            $"[grey]Browsed {browsed.Count} nodes in {(DateTimeOffset.UtcNow - started).TotalSeconds:0.0}s.[/]"
        );

        return browsed;
    }
    catch (Exception exception)
    {
        AnsiConsole.MarkupLine($"[red]Browse failed:[/] {Markup.Escape(Describe(exception))}");
        return null;
    }
}

/// <summary>Closes the main connection and the extra reader connections.</summary>
async Task DisconnectAllAsync()
{
    foreach (S7CommPlusClient reader in extraReaders)
    {
        await reader.DisposeAsync();
    }

    extraReaders.Clear();
    await client.DisconnectAsync();
}

/// <summary>Runs <c>--list</c>, <c>--read</c> or <c>--watch</c> without prompts and disconnects.</summary>
async Task<int> RunScriptedAsync(string command, string[] paths, TimeSpan? watchInterval)
{
    try
    {
        S7CommPlusBrowseNode?[] nodes = new S7CommPlusBrowseNode?[paths.Length];

        for (int i = 0; i < paths.Length; i++)
        {
            nodes[i] = await FindNodeAsync(paths[i]);

            if (nodes[i] is null)
            {
                AnsiConsole.MarkupLine($"[red]Not found:[/] {Markup.Escape(paths[i])}");
                return 4;
            }
        }

        if (command == "--list")
        {
            S7CommPlusBrowseNode? node = nodes.FirstOrDefault();
            IReadOnlyList<S7CommPlusBrowseNode> level = await BrowseCachedAsync(node);
            Table table = new Table().RoundedBorder().AddColumns("Name", "Type", "Kind", "Symbol path");

            foreach (S7CommPlusBrowseNode child in level)
            {
                string kind =
                    IsLeaf(child) ? "leaf"
                    : child.IsArray ? "array"
                    : child.IsStructure ? "structure"
                    : "block";
                table.AddRow(
                    Markup.Escape(child.Name ?? "-"),
                    Markup.Escape(child.NativeTypeName ?? "-"),
                    kind,
                    Markup.Escape(child.SymbolPath ?? "-")
                );
            }

            AnsiConsole.Write(table);
        }
        else
        {
            selection.AddRange(nodes!);

            if (command == "--watch")
            {
                // "auto" (null) must not prompt here: use the suggested safe interval.
                await WatchSelectionAsync(watchInterval ?? TimeSpan.Zero);
            }
            else
            {
                await ReadSelectionAsync();
            }
        }
    }
    catch (Exception exception)
    {
        AnsiConsole.MarkupLine($"[red]Failed:[/] {Markup.Escape(Describe(exception))}");
        return 5;
    }
    finally
    {
        await DisconnectAllAsync();
    }

    return 0;
}

/// <summary>Finds the node with the symbol path <paramref name="path"/> by browsing down from the data blocks.</summary>
async Task<S7CommPlusBrowseNode?> FindNodeAsync(string path)
{
    S7CommPlusBrowseNode? parent = null;

    while (true)
    {
        S7CommPlusBrowseNode? next = null;

        foreach (S7CommPlusBrowseNode node in await BrowseCachedAsync(parent))
        {
            if (node.SymbolPath == path)
            {
                return node;
            }

            if (
                node.HasChildren
                && (
                    path.StartsWith(node.SymbolPath + ".", StringComparison.Ordinal)
                    || path.StartsWith(node.SymbolPath + "[", StringComparison.Ordinal)
                )
            )
            {
                next = node;
                break;
            }
        }

        if (next is null)
        {
            return null;
        }

        parent = next;
    }
}

/// <summary>The children of a node (the data blocks for <c>null</c>), browsed once and then cached. No UI.</summary>
async Task<IReadOnlyList<S7CommPlusBrowseNode>> BrowseCachedAsync(S7CommPlusBrowseNode? node)
{
    string key = node?.SymbolPath ?? string.Empty;

    if (!children.TryGetValue(key, out IReadOnlyList<S7CommPlusBrowseNode>? browsed))
    {
        browsed = await browser.BrowseNodeAsync(node?.SymbolPath!);
        children[key] = browsed;
    }

    return browsed;
}

async Task ShowCpuInfoAsync()
{
    Grid grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();

    try
    {
        S7CommPlusCpuInfo info = await client.GetCpuInfoAsync();
        grid.AddRow("[grey]PLC name[/]", Markup.Escape(info.PlcName ?? "-"));
        grid.AddRow("[grey]Project[/]", Markup.Escape(info.ProjectName ?? "-"));
        grid.AddRow("[grey]Order number[/]", Markup.Escape(info.CpuMlfb ?? "-"));
        grid.AddRow("[grey]Serial[/]", Markup.Escape(info.CpuSerial ?? "-"));
        grid.AddRow("[grey]Firmware[/]", info.CpuFirmware?.ToString() ?? "-");
        grid.AddRow("[grey]TIA version[/]", info.VersionTia?.ToString() ?? "-");
    }
    catch (Exception exception)
    {
        grid.AddRow("[grey]CPU info[/]", $"[red]{Markup.Escape(Describe(exception))}[/]");
    }

    try
    {
        S7CommPlusCpuState state = await client.GetCpuStateAsync();
        grid.AddRow(
            "[grey]Operating state[/]",
            state.IsRun ? "[green]Run[/]" : Markup.Escape(state.OperatingState.ToString())
        );
    }
    catch (Exception exception)
    {
        grid.AddRow("[grey]Operating state[/]", $"[red]{Markup.Escape(Describe(exception))}[/]");
    }

    AnsiConsole.Write(new Panel(grid).Header("CPU").RoundedBorder());
}

string Title()
{
    string path =
        open.Count == 0
            ? "Data blocks"
            : "Data blocks / " + string.Join(" / ", open.Reverse().Select(node => node.Name));

    return $"[bold]{Markup.Escape(path)}[/]  [grey]({selection.Count} selected; type to search)[/]";
}

IEnumerable<MenuItem> MainMenu(S7CommPlusBrowseNode? current, IReadOnlyList<S7CommPlusBrowseNode> level)
{
    if (current is not null)
    {
        yield return new MenuItem(".. up", MenuAction.Up);
        // Every node can be selected: a structure (or a whole data block) is read as one nested value.
        yield return new MenuItem(
            IsSelected(current) ? $"Deselect {current.Name}" : $"Select {current.Name}",
            MenuAction.ToggleSelection,
            current
        );
        yield return new MenuItem($"Details of {current.Name}", MenuAction.Details, current);
    }

    foreach (S7CommPlusBrowseNode child in level)
    {
        // A node with children opens (and is selected from inside); a leaf is selected.
        MenuAction action = child.HasChildren ? MenuAction.Open : MenuAction.ToggleSelection;

        yield return new MenuItem(NodeLabel(child), action, child);
    }

    yield return new MenuItem($"> Show selection ({selection.Count})", MenuAction.ShowSelection);
    yield return new MenuItem("> Read selection", MenuAction.ReadSelection);
    yield return new MenuItem("> Watch selection", MenuAction.WatchSelection);
    yield return new MenuItem("> CPU info", MenuAction.CpuInfo);
    yield return new MenuItem("> Browse again", MenuAction.Refresh);
    yield return new MenuItem("> Quit", MenuAction.Quit);
}

// Scalars and arrays of scalars are read as one tag; structures, arrays of structures and data blocks member by member.
// A data block is no structure but has children; an array of scalars has children (its elements) but is read whole.
static bool IsLeaf(S7CommPlusBrowseNode node) => !node.IsStructure && (!node.HasChildren || node.IsArray);

/// <summary>The label of a node in the menu, as plain text.</summary>
string NodeLabel(S7CommPlusBrowseNode node)
{
    string mark = IsSelected(node) ? "✔" : " ";
    string icon = node.IsStructure ? "■" : "•"; // Not emoji: search highlighting miscounts surrogate pairs.
    string dataType = string.IsNullOrEmpty(node.NativeTypeName) ? string.Empty : $" : {node.NativeTypeName}";
    string more = node.HasChildren ? " ›" : string.Empty;

    return $"{mark} {icon} {node.Name}{dataType}{more}";
}

bool IsSelected(S7CommPlusBrowseNode node) => selection.Any(selected => selected.SymbolPath == node.SymbolPath);

void ToggleSelection(S7CommPlusBrowseNode node)
{
    if (selection.RemoveAll(selected => selected.SymbolPath == node.SymbolPath) == 0)
    {
        selection.Add(node);
    }
}

void ShowDetails(S7CommPlusBrowseNode node)
{
    Grid grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
    grid.AddRow("[grey]Name[/]", Markup.Escape(node.Name ?? "-"));
    grid.AddRow("[grey]Symbol path[/]", Markup.Escape(node.SymbolPath ?? "-"));
    grid.AddRow("[grey]Type[/]", Markup.Escape(node.NativeTypeName ?? "-"));
    grid.AddRow("[grey]Soft data type[/]", node.Softdatatype.ToString());
    grid.AddRow("[grey]Structure[/]", node.IsStructure ? "yes" : "no");
    grid.AddRow("[grey]Array[/]", node.IsArray ? $"yes ({node.ArrayDimension?.ToString() ?? "?"} elements)" : "no");
    grid.AddRow("[grey]String length[/]", node.StringLength?.ToString() ?? "-");
    grid.AddRow("[grey]Access sequence[/]", Markup.Escape(node.AccessSequence ?? "-"));
    grid.AddRow("[grey]Has children[/]", node.HasChildren ? "yes" : "no");
    AnsiConsole.Write(new Panel(grid).Header("Node").RoundedBorder());
}

void ShowSelection()
{
    if (selection.Count == 0)
    {
        AnsiConsole.MarkupLine("[grey]Nothing selected.[/]");
        return;
    }

    Table table = new Table().RoundedBorder().AddColumns("Name", "Type", "Symbol path");

    foreach (S7CommPlusBrowseNode node in selection)
    {
        table.AddRow(
            Markup.Escape(node.Name ?? "-"),
            Markup.Escape(node.NativeTypeName ?? "-"),
            Markup.Escape(node.SymbolPath ?? "-")
        );
    }

    AnsiConsole.Write(table);
}

async Task ReadSelectionAsync()
{
    if (selection.Count == 0)
    {
        AnsiConsole.MarkupLine("[grey]Nothing selected.[/]");
        return;
    }

    PreparedSelection prepared;
    ReadOutcome read;

    try
    {
        // As a connector would: collect the leaves once, resolve all their symbols in one go, then read in chunks.
        (prepared, read) = await AnsiConsole
            .Status()
            .StartAsync("Reading...", async status =>
            {
                PreparedSelection p = await PrepareAsync(message => status.Status(message));
                return (p, await ReadPreparedAsync(p, message => status.Status(message)));
            });
    }
    catch (Exception exception)
    {
        AnsiConsole.MarkupLine($"[red]Read failed:[/] {Markup.Escape(Describe(exception))}");
        return;
    }

    Dictionary<string, LeafValue> values = read.Values;

    // Collecting and resolving happen once per configuration in a connector; only the read repeats every poll.
    AnsiConsole.MarkupLine(
        $"[grey]{values.Count} tags: collecting members {prepared.Collecting.TotalSeconds:0.00}s, "
            + $"resolving symbols {prepared.Resolving.TotalSeconds:0.00}s,[/] [bold]reading {read.Duration.TotalSeconds:0.000}s[/]"
    );

    Table table = new Table().RoundedBorder().AddColumns("Symbol", "Value", "Result");
    // Structured values are printed below the table: wrapped in a cell, the JSON becomes unreadable.
    List<(string Path, object? Value)> structures = [];

    foreach (S7CommPlusBrowseNode node in selection)
    {
        List<S7CommPlusBrowseNode> leaves = prepared.LeavesOf[node];
        int failed = leaves.Count(leaf => !values[leaf.SymbolPath].IsSuccess);

        if (IsLeaf(node))
        {
            LeafValue value = values[node.SymbolPath];
            table.AddRow(
                Markup.Escape(node.SymbolPath),
                Markup.Escape(value.IsSuccess ? Format(value.Value) : "-"),
                value.IsSuccess ? "[green]ok[/]" : $"[red]{Markup.Escape(value.Result)}[/]"
            );
            continue;
        }

        // A structure: one nested value, as the OPC UA connector delivers it; failed members are null.
        structures.Add((node.SymbolPath, await AssembleAsync(node, values)));
        table.AddRow(
            Markup.Escape(node.SymbolPath),
            "[grey](structure, see below)[/]",
            failed == 0
                ? $"[green]ok[/] [grey]({leaves.Count} members)[/]"
                : $"[red]{failed} of {leaves.Count} members failed[/]"
        );

        foreach (S7CommPlusBrowseNode leaf in leaves.Where(leaf => !values[leaf.SymbolPath].IsSuccess))
        {
            table.AddRow(
                Markup.Escape("  " + leaf.SymbolPath),
                "-",
                $"[red]{Markup.Escape(values[leaf.SymbolPath].Result)}[/]"
            );
        }
    }

    AnsiConsole.Write(table);

    foreach ((string path, object? value) in structures)
    {
        AnsiConsole.Write(new Rule(Markup.Escape(path)).LeftJustified());
        // Plain output: no wrapping or markup parsing of the JSON.
        Console.WriteLine(Format(value));
    }
}

/// <summary>
/// Polls the selection like a connector would and reports only what changed, as OPC UA monitored items do: every
/// value once at the start, then a leaf when its value or read result changed, and a structure when any of its
/// members did. A cycle that takes longer than the interval is not queued up: the next one starts right away.
/// </summary>
/// <param name="interval">
/// The poll interval; <c>null</c> to ask after the first read, which suggests one; <see cref="TimeSpan.Zero"/> to use
/// the suggested one without asking.
/// </param>
async Task WatchSelectionAsync(TimeSpan? interval)
{
    if (selection.Count == 0)
    {
        AnsiConsole.MarkupLine("[grey]Nothing selected.[/]");
        return;
    }

    PreparedSelection prepared;
    ReadOutcome first;

    try
    {
        (prepared, first) = await AnsiConsole
            .Status()
            .StartAsync("Preparing...", async status =>
            {
                PreparedSelection p = await PrepareAsync(message => status.Status(message));
                return (p, await ReadPreparedAsync(p, message => status.Status(message)));
            });
    }
    catch (Exception exception)
    {
        AnsiConsole.MarkupLine($"[red]Watch failed:[/] {Markup.Escape(Describe(exception))}");
        return;
    }

    // The safe interval: the measured read time with 50% headroom, rounded up to 50 ms, at least 100 ms.
    TimeSpan suggested = TimeSpan.FromMilliseconds(
        Math.Max(100, Math.Ceiling(first.Duration.TotalMilliseconds * 1.5 / 50) * 50)
    );
    AnsiConsole.MarkupLine(
        $"{first.Values.Count} tags in {selection.Count} selected node(s); one read takes "
            + $"[bold]{first.Duration.TotalMilliseconds:0} ms[/], so the shortest safe interval is "
            + $"[bold]{suggested.TotalMilliseconds:0} ms[/]."
    );

    if (interval == TimeSpan.Zero)
    {
        // --watch auto
        interval = suggested;
    }
    else if (interval is null)
    {
        int milliseconds = AnsiConsole.Prompt(
            new TextPrompt<int>("Poll interval in ms:")
                .DefaultValue((int)suggested.TotalMilliseconds)
                .Validate(ms => ms >= 10 ? ValidationResult.Success() : ValidationResult.Error("At least 10 ms."))
        );
        interval = TimeSpan.FromMilliseconds(milliseconds);
    }

    if (interval < suggested)
    {
        AnsiConsole.MarkupLine(
            $"[yellow]{interval.Value.TotalMilliseconds:0} ms is below the safe interval; expect cycles that overrun.[/]"
        );
    }

    using CancellationTokenSource stop = new();
    ConsoleCancelEventHandler onCancel = (_, e) =>
    {
        e.Cancel = true;
        stop.Cancel();
    };
    Console.CancelKeyPress += onCancel;
    // Any key stops an interactive watch; Ctrl+C works always.
    Task keyWatcher = Console.IsInputRedirected
        ? Task.CompletedTask
        : Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                if (Console.KeyAvailable)
                {
                    Console.ReadKey(intercept: true);
                    stop.Cancel();
                }

                await Task.Delay(50);
            }
        });

    AnsiConsole.MarkupLine(
        $"Watching every [bold]{interval.Value.TotalMilliseconds:0} ms[/]. "
            + (Console.IsInputRedirected ? "Ctrl+C stops." : "Press any key to stop.")
    );

    Dictionary<string, LeafValue> previous = first.Values;
    ReportChanges(prepared, previous: null, current: previous, DateTimeOffset.Now);

    int cycles = 1,
        overruns = 0,
        failures = 0,
        reported = selection.Count;
    TimeSpan total = first.Duration,
        longest = first.Duration;
    long due = Stopwatch.GetTimestamp();

    try
    {
        while (true)
        {
            // Fixed rate: the next cycle is due one interval after the previous one was due, not after it ended.
            due += (long)(interval.Value.TotalSeconds * Stopwatch.Frequency);
            TimeSpan wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), due);

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, stop.Token);
            }
            else
            {
                // Overrun: start now and do not try to catch up on the missed cycles.
                due = Stopwatch.GetTimestamp();
                overruns++;

                if (overruns == 1 || overruns % 50 == 0)
                {
                    AnsiConsole.MarkupLine(
                        $"[yellow]Cycle overran the interval ({overruns} so far); the last read took "
                            + $"{longest.TotalMilliseconds:0} ms at most.[/]"
                    );
                }
            }

            stop.Token.ThrowIfCancellationRequested();
            ReadOutcome read;

            try
            {
                read = await ReadPreparedAsync(prepared, report: null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The driver reconnects by itself; keep polling.
                failures++;
                AnsiConsole.MarkupLine(
                    $"[red]{DateTimeOffset.Now:HH:mm:ss.fff} read failed:[/] {Markup.Escape(Describe(exception))}"
                );
                continue;
            }

            cycles++;
            total += read.Duration;
            longest = read.Duration > longest ? read.Duration : longest;
            reported += ReportChanges(prepared, previous, read.Values, DateTimeOffset.Now);
            previous = read.Values;
        }
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    finally
    {
        Console.CancelKeyPress -= onCancel;
        stop.Cancel();
        await keyWatcher;
    }

    AnsiConsole.MarkupLine(
        $"Stopped after [bold]{cycles}[/] cycles: average read {total.TotalMilliseconds / cycles:0} ms, longest "
            + $"{longest.TotalMilliseconds:0} ms, {overruns} overrun(s), {failures} failed read(s), {reported} change(s) reported."
    );
}

/// <summary>
/// Prints the selected nodes whose value changed between <paramref name="previous"/> and <paramref name="current"/>
/// (all of them when <paramref name="previous"/> is <c>null</c>) and returns how many.
/// </summary>
int ReportChanges(
    PreparedSelection prepared,
    Dictionary<string, LeafValue>? previous,
    Dictionary<string, LeafValue> current,
    DateTimeOffset at
)
{
    const int MaxMembersShown = 10;
    string time = at.ToString("HH:mm:ss.fff");
    int count = 0;

    foreach (S7CommPlusBrowseNode node in selection)
    {
        List<S7CommPlusBrowseNode> leaves = prepared.LeavesOf[node];
        List<S7CommPlusBrowseNode> changed = previous is null
            ? leaves
            : [.. leaves.Where(leaf => !LeafValue.AreEqual(previous[leaf.SymbolPath], current[leaf.SymbolPath]))];

        if (changed.Count == 0)
        {
            continue;
        }

        count++;

        if (IsLeaf(node))
        {
            AnsiConsole.MarkupLine(
                $"[grey]{time}[/] [blue]{Markup.Escape(node.SymbolPath)}[/] = {Markup.Escape(Show(current[node.SymbolPath]))}"
                    + (
                        previous is null
                            ? " [grey](initial)[/]"
                            : $" [grey](was {Markup.Escape(Show(previous[node.SymbolPath]))})[/]"
                    )
            );
            continue;
        }

        int failed = leaves.Count(leaf => !current[leaf.SymbolPath].IsSuccess);
        AnsiConsole.MarkupLine(
            $"[grey]{time}[/] [blue]{Markup.Escape(node.SymbolPath)}[/] "
                + (
                    previous is null
                        ? $"[grey](initial, {leaves.Count} members{(failed > 0 ? $", [red]{failed} failed[/]" : "")})[/]"
                        : $"[grey]({changed.Count} of {leaves.Count} members changed)[/]"
                )
        );

        // The initial value of a structure is the whole read; only its first members are listed.
        foreach (S7CommPlusBrowseNode leaf in changed.Take(MaxMembersShown))
        {
            string member = leaf.SymbolPath[(node.SymbolPath.Length + 1)..];
            AnsiConsole.MarkupLine(
                $"    {Markup.Escape(member)} = {Markup.Escape(Show(current[leaf.SymbolPath]))}"
                    + (previous is null ? "" : $" [grey](was {Markup.Escape(Show(previous[leaf.SymbolPath]))})[/]")
            );
        }

        if (changed.Count > MaxMembersShown)
        {
            AnsiConsole.MarkupLine($"    [grey]... and {changed.Count - MaxMembersShown} more[/]");
        }
    }

    return count;

    static string Show(LeafValue value) => value.IsSuccess ? FormatCompact(value.Value) : $"<{value.Result}>";
}

/// <summary>Collects the leaves of every selected node and resolves their symbols to tags; done once per selection.</summary>
async Task<PreparedSelection> PrepareAsync(Action<string> report)
{
    long phase = Stopwatch.GetTimestamp();
    Dictionary<S7CommPlusBrowseNode, List<S7CommPlusBrowseNode>> leavesOf = [];

    foreach (S7CommPlusBrowseNode node in selection)
    {
        report($"Collecting the members of {node.Name}...");
        List<S7CommPlusBrowseNode> leaves = [];
        await CollectLeavesAsync(node, leaves);
        leavesOf[node] = leaves;
    }

    TimeSpan collecting = Stopwatch.GetElapsedTime(phase);
    phase = Stopwatch.GetTimestamp();
    string[] symbols = [.. leavesOf.Values.SelectMany(leaves => leaves).Select(leaf => leaf.SymbolPath).Distinct()];
    report($"Resolving {symbols.Length} symbols...");
    IReadOnlyDictionary<string, PlcTag> tags = await client.GetTagsBySymbolsAsync(symbols);
    TimeSpan resolving = Stopwatch.GetElapsedTime(phase);

    while (extraReaders.Count < readerCount - 1)
    {
        report($"Opening reader connection {extraReaders.Count + 2}...");
        S7CommPlusClient reader = new(CreateOptions());
        await reader.ConnectAsync();
        extraReaders.Add(reader);
    }

    return new PreparedSelection(leavesOf, symbols, tags, collecting, resolving);
}

/// <summary>Reads the tags of a prepared selection once; what repeats every poll cycle.</summary>
async Task<ReadOutcome> ReadPreparedAsync(PreparedSelection prepared, Action<string>? report)
{
    long started = Stopwatch.GetTimestamp();
    IReadOnlyDictionary<string, PlcTag> tags = prepared.Tags;
    // One ReadAsync runs under one RequestTimeout (5 s) however many tags it has, so a large selection is read in
    // chunks, each with the full timeout. PlcTag has reference equality.
    ConcurrentDictionary<PlcTag, S7CommPlusTagReadResult> byTag = new();
    ConcurrentQueue<PlcTag[]> chunks = new(tags.Values.Chunk(ReadChunkSize));
    int done = 0;
    report?.Invoke($"Reading {tags.Count} tags ({readerCount} connection(s), pipeline depth {pipelineDepth})...");

    // Each connection takes the next chunk until none is left.
    await Task.WhenAll(
        new[] { client }
            .Concat(extraReaders)
            .Select(async reader =>
            {
                while (chunks.TryDequeue(out PlcTag[]? chunk))
                {
                    S7CommPlusBatchResult<S7CommPlusTagReadResult> result = await reader.ReadAsync(chunk);

                    foreach (S7CommPlusTagReadResult item in result.Items)
                    {
                        byTag[item.Tag] = item;
                    }

                    report?.Invoke($"Reading {Interlocked.Add(ref done, chunk.Length)} of {tags.Count} tags...");
                }
            })
    );

    TimeSpan duration = Stopwatch.GetElapsedTime(started);
    Dictionary<string, LeafValue> values = new(prepared.Symbols.Length, StringComparer.Ordinal);

    foreach (string symbol in prepared.Symbols)
    {
        // The tag objects are reused every cycle, so the value is copied out (see LeafValue.Snapshot).
        values[symbol] =
            !tags.TryGetValue(symbol, out PlcTag? tag) ? LeafValue.NotResolved
            : !byTag.TryGetValue(tag, out S7CommPlusTagReadResult read) ? LeafValue.NotRead
            : read.IsSuccess ? new LeafValue(true, LeafValue.Snapshot(tag.GetValue()), "ok")
            : new LeafValue(false, null, $"0x{read.ItemError:X}");
    }

    return new ReadOutcome(values, duration);
}

/// <summary>
/// The value of a node built from the leaf values: an object per structure or data block, a list per array of
/// structures (its children are the elements [0], [1], ...), the read value for a leaf.
/// </summary>
async Task<object?> AssembleAsync(S7CommPlusBrowseNode node, Dictionary<string, LeafValue> values)
{
    if (IsLeaf(node))
    {
        return values[node.SymbolPath].Value;
    }

    IReadOnlyList<S7CommPlusBrowseNode> members = await BrowseCachedAsync(node);

    // The driver names the elements after the array, e.g. Steps[0], Steps[1].
    if (node.IsArray && members.All(member => member.Name.StartsWith(node.Name + "[", StringComparison.Ordinal)))
    {
        List<object?> elements = new(members.Count);

        foreach (S7CommPlusBrowseNode member in members)
        {
            elements.Add(await AssembleAsync(member, values));
        }

        return elements;
    }

    Dictionary<string, object?> fields = new(members.Count, StringComparer.Ordinal);

    foreach (S7CommPlusBrowseNode member in members)
    {
        fields[member.Name] = await AssembleAsync(member, values);
    }

    return fields;
}

/// <summary>Adds the leaves at and below <paramref name="node"/> to <paramref name="leaves"/>, browsing as needed.</summary>
async Task CollectLeavesAsync(S7CommPlusBrowseNode node, List<S7CommPlusBrowseNode> leaves)
{
    if (IsLeaf(node))
    {
        leaves.Add(node);
        return;
    }

    if (!node.HasChildren)
    {
        // E.g. an empty structure.
        return;
    }

    foreach (S7CommPlusBrowseNode member in await BrowseCachedAsync(node))
    {
        await CollectLeavesAsync(member, leaves);
    }
}

static string Describe(Exception exception) =>
    exception switch
    {
        S7CommPlusException s7 =>
            $"{s7.GetType().Name} in {s7.Operation} (code {s7.ErrorCode}, transient: {s7.IsTransient}): {s7.Message}",
        _ => $"{exception.GetType().Name}: {exception.Message}",
    } + (exception.InnerException is { } inner ? $" -> {inner.GetType().Name}: {inner.Message}" : string.Empty);

static string Format(object? value) =>
    value switch
    {
        null => "<null>",
        string s => $"\"{s}\"",
        // Arrays and other aggregates.
        _ when value is not IFormattable => JsonSerializer.Serialize(value, JsonOptions.Indented),
        _ => value.ToString() ?? string.Empty,
    };

/// <summary>Like <see cref="Format"/>, on one line.</summary>
static string FormatCompact(object? value) =>
    value switch
    {
        null => "<null>",
        string s => $"\"{s}\"",
        _ when value is not IFormattable => JsonSerializer.Serialize(value),
        _ => value.ToString() ?? string.Empty,
    };

internal enum MenuAction
{
    Open,
    Up,
    Details,
    ToggleSelection,
    ShowSelection,
    ReadSelection,
    WatchSelection,
    CpuInfo,
    Refresh,
    Quit,
}

internal sealed record MenuItem(string Label, MenuAction Action, S7CommPlusBrowseNode? Node = null);

internal static partial class Program
{
    /// <summary>
    /// Tags per ReadAsync call. Measured on an S7-1513 (FW 2.9): about 0.1-0.4 ms per tag, so 1000 tags take well
    /// under a second, far below the 5 s request timeout.
    /// </summary>
    internal const int ReadChunkSize = 1000;
}

/// <summary>The outcome of reading one leaf tag.</summary>
internal sealed record LeafValue(bool IsSuccess, object? Value, string Result)
{
    public static readonly LeafValue NotResolved = new(false, null, "not resolved");
    public static readonly LeafValue NotRead = new(false, null, "not read");

    /// <summary>A copy of an array value, so the next read into the same tag cannot change it.</summary>
    public static object? Snapshot(object? value) => value is Array array ? array.Clone() : value;

    /// <summary>Whether two reads of the same tag are the same: same result and equal values, arrays element by element.</summary>
    public static bool AreEqual(LeafValue a, LeafValue b) =>
        a.IsSuccess == b.IsSuccess && a.Result == b.Result && ValuesEqual(a.Value, b.Value);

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

/// <summary>A selection ready for reading: its leaves and their resolved tags.</summary>
internal sealed record PreparedSelection(
    Dictionary<S7CommPlusBrowseNode, List<S7CommPlusBrowseNode>> LeavesOf,
    string[] Symbols,
    IReadOnlyDictionary<string, PlcTag> Tags,
    TimeSpan Collecting,
    TimeSpan Resolving
);

/// <summary>One read of a prepared selection: the value per leaf symbol and how long the read took.</summary>
internal sealed record ReadOutcome(Dictionary<string, LeafValue> Values, TimeSpan Duration);

internal static class JsonOptions
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
