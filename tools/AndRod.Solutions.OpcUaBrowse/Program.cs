// Browses an OPC UA server through the project's connector (IDataSourceConnector.BrowseAsync) and lets you
// navigate the tree, select nodes as a UI would, and read the selected nodes once.
//
// Usage:
//   dotnet run --project tools/AndRod.Solutions.OpcUaBrowse -- <endpoint>
//
// Example:
//   dotnet run --project tools/AndRod.Solutions.OpcUaBrowse -- opc.tcp://sartana:50000
//
// Navigation: arrow keys and Enter; type to search the current level. Opening a node shows its children;
// "Select" adds it to the selection, "Read selection" reads all selected nodes through ReadAsync.
//
// Login and security come from environment variables:
//   OPCUA_USER      user name (default: anonymous)
//   OPCUA_PASSWORD  password; empty or unset means anonymous login
//   OPCUA_SECURITY  security policy, e.g. None or Basic256Sha256 (default: None)
//   OPCUA_LOGLEVEL  connector log level, e.g. Debug or Warning (default: Warning)

using System.Text.Json;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.DependencyInjection;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spectre.Console;

if (args.Length != 1 || !Uri.TryCreate(args[0], UriKind.Absolute, out Uri? endpoint))
{
    Console.Error.WriteLine("Usage: <endpoint>");
    Console.Error.WriteLine("  e.g. opc.tcp://sartana:50000");
    return 1;
}

string userName = Environment.GetEnvironmentVariable("OPCUA_USER") is { Length: > 0 } user
    ? user
    : "anonymous";
string password = Environment.GetEnvironmentVariable("OPCUA_PASSWORD") ?? string.Empty;
string securityPolicy = Environment.GetEnvironmentVariable("OPCUA_SECURITY") is { Length: > 0 } policy
    ? policy
    : "None";
LogLevel logLevel = Enum.TryParse(
    Environment.GetEnvironmentVariable("OPCUA_LOGLEVEL"),
    ignoreCase: true,
    out LogLevel level
)
    ? level
    : LogLevel.Warning;

await using ServiceProvider services = new ServiceCollection()
    .AddLogging(logging => logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(logLevel))
    .AddOpcUaInfrastructure(options =>
    {
        // Keep the client certificate next to the tool instead of the default location.
        options.PkiRoot = Path.Combine(AppContext.BaseDirectory, "pki");
        // Homelab only: trust the server's self-signed certificate without importing it first.
        options.AutoAcceptUntrustedCertificates = true;
    })
    .BuildServiceProvider();

OpcUaDataSourceConfiguration configuration = OpcUaDataSourceConfiguration.Create(
    endpoint,
    securityPolicy,
    userName,
    password.Length == 0 ? Secret.Empty : Secret.Create(password).Value
);

// Browsing needs no variables; the connectors of all sources share the one session to the server.
await using IDataSourceConnector browser = CreateConnector(
    OpcUaDataSource.Create("Console browser", configuration)
);

AnsiConsole.MarkupLine(
    $"Connecting to [blue]{Markup.Escape(endpoint.ToString())}[/] (security: {Markup.Escape(securityPolicy)}, "
        + $"user: {Markup.Escape(password.Length == 0 ? "anonymous" : userName)})..."
);

Result connected = await browser.ConnectAsync();

if (!connected.IsSuccess)
{
    AnsiConsole.MarkupLine($"[red]Connect failed:[/] {Markup.Escape(Describe(connected))}");
    return 2;
}

DataSourceBrowseResult? browsed = await BrowseAsync();

if (browsed is null)
{
    return 3;
}

// Selected paths, in the order they were selected.
List<DataSourceNode> selection = [];
// The open nodes from the root down; empty at the root.
Stack<DataSourceNode> open = new();

while (true)
{
    IReadOnlyList<DataSourceNode> children = open.TryPeek(out DataSourceNode? current)
        ? current.Children
        : browsed.Nodes;

    MenuItem choice = AnsiConsole.Prompt(
        new SelectionPrompt<MenuItem>()
            .Title(Title())
            .PageSize(20)
            .EnableSearch()
            // Plain text, escaped: search highlighting breaks markup in the labels.
            .UseConverter(item => Markup.Escape(item.Label))
            .AddChoices(MainMenu(current, children))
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
        case MenuAction.Refresh:
            browsed = await BrowseAsync() ?? browsed;
            // The open nodes are from the old tree.
            open.Clear();
            break;
        case MenuAction.Quit:
            AnsiConsole.MarkupLine("Disconnecting...");
            await browser.DisconnectAsync();
            return 0;
    }
}

IDataSourceConnector CreateConnector(OpcUaDataSource source)
{
    return services
        .GetServices<IDataSourceConnectorFactory>()
        .Single(factory => factory.CanCreate(source))
        .Create(source);
}

async Task<DataSourceBrowseResult?> BrowseAsync()
{
    DateTimeOffset started = DateTimeOffset.UtcNow;
    Result<DataSourceBrowseResult> result = await AnsiConsole
        .Status()
        .StartAsync("Browsing the server...", _ => browser.BrowseAsync());

    if (!result.IsSuccess)
    {
        AnsiConsole.MarkupLine($"[red]Browse failed:[/] {Markup.Escape(Describe(result))}");
        return null;
    }

    int count = CountNodes(result.Value.Nodes);
    AnsiConsole.MarkupLine(
        $"Browsed [green]{count}[/] nodes in {(DateTimeOffset.UtcNow - started).TotalSeconds:0.0}s."
            + (result.Value.IsTruncated ? " [yellow]The address space was truncated.[/]" : string.Empty)
    );

    return result.Value;
}

string Title()
{
    string path = open.Count == 0
        ? "Objects"
        : "Objects / " + string.Join(" / ", open.Reverse().Select(node => node.Name));

    return $"[bold]{Markup.Escape(path)}[/]  [grey]({selection.Count} selected; type to search)[/]";
}

IEnumerable<MenuItem> MainMenu(DataSourceNode? current, IReadOnlyList<DataSourceNode> children)
{
    if (current is not null)
    {
        yield return new MenuItem(".. up", MenuAction.Up);

        if (current.IsSelectable)
        {
            yield return new MenuItem(
                IsSelected(current) ? $"Deselect {current.Name}" : $"Select {current.Name}",
                MenuAction.ToggleSelection,
                current
            );
        }

        yield return new MenuItem($"Details of {current.Name}", MenuAction.Details, current);
    }

    foreach (DataSourceNode child in children)
    {
        // A node with children opens; a leaf is selected (or shows its details if it cannot be).
        MenuAction action = child.Children.Count > 0 ? MenuAction.Open
            : child.IsSelectable ? MenuAction.ToggleSelection
            : MenuAction.Details;

        yield return new MenuItem(NodeLabel(child), action, child);
    }

    yield return new MenuItem($"> Show selection ({selection.Count})", MenuAction.ShowSelection);
    yield return new MenuItem("> Read selection", MenuAction.ReadSelection);
    yield return new MenuItem("> Browse again", MenuAction.Refresh);
    yield return new MenuItem("> Quit", MenuAction.Quit);
}

/// <summary>The label of a node in the menu, as plain text.</summary>
string NodeLabel(DataSourceNode node)
{
    string mark = IsSelected(node) ? "✔" : " ";
    string icon = node.Kind == DataSourceNodeKind.Object ? "■" : "•"; // Not emoji: search highlighting miscounts surrogate pairs.
    string dataType = node.DataType is null ? string.Empty : $" : {node.DataType}";
    string children = node.Children.Count > 0 ? $" ({node.Children.Count}) ›" : string.Empty;
    string unreadable = node.IsSelectable ? string.Empty : " (not readable)";

    return $"{mark} {icon} {node.Name}{dataType}{children}{unreadable}";
}

bool IsSelected(DataSourceNode node) => selection.Any(selected => selected.Path == node.Path);

void ToggleSelection(DataSourceNode node)
{
    if (selection.RemoveAll(selected => selected.Path == node.Path) == 0)
    {
        selection.Add(node);
    }
}

void ShowDetails(DataSourceNode node)
{
    Grid grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
    grid.AddRow("[grey]Name[/]", Markup.Escape(node.Name));
    grid.AddRow("[grey]Path[/]", Markup.Escape(node.Path));
    grid.AddRow("[grey]Path length[/]", node.Path.Length > 200 ? $"[red]{node.Path.Length} (over 200)[/]" : node.Path.Length.ToString());
    grid.AddRow("[grey]Kind[/]", node.Kind.ToString());
    grid.AddRow("[grey]Data type[/]", Markup.Escape(node.DataType ?? "-"));
    grid.AddRow("[grey]Selectable[/]", node.IsSelectable ? "yes" : "[red]no[/]");
    grid.AddRow("[grey]Children[/]", node.Children.Count.ToString());
    AnsiConsole.Write(new Panel(grid).Header("Node").RoundedBorder());
}

void ShowSelection()
{
    if (selection.Count == 0)
    {
        AnsiConsole.MarkupLine("[grey]Nothing selected.[/]");
        return;
    }

    Table table = new Table().RoundedBorder().AddColumns("Name", "Kind", "Data type", "Path");

    foreach (DataSourceNode node in selection)
    {
        table.AddRow(
            Markup.Escape(node.Name),
            node.Kind.ToString(),
            Markup.Escape(node.DataType ?? "-"),
            Markup.Escape(node.Path)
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

    // As the application would: a data source with the selected paths as its variables.
    OpcUaDataSource source = OpcUaDataSource.Create("Console reader", configuration);

    foreach (DataSourceNode node in selection)
    {
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(node.Path));
    }

    await using IDataSourceConnector reader = CreateConnector(source);
    Result<IReadOnlyList<DataPoint>> result = await AnsiConsole
        .Status()
        .StartAsync(
            "Reading...",
            async _ =>
            {
                Result readerConnected = await reader.ConnectAsync();

                return readerConnected.IsSuccess
                    ? await reader.ReadAsync()
                    : Result<IReadOnlyList<DataPoint>>.Unavailable([.. readerConnected.Errors]);
            }
        );

    if (!result.IsSuccess)
    {
        AnsiConsole.MarkupLine($"[red]Read failed:[/] {Markup.Escape(Describe(result))}");
        return;
    }

    Table table = new Table().RoundedBorder().AddColumns("Path", "Value", "Quality", "Source time");

    foreach (DataPoint point in result.Value)
    {
        string quality = point.Quality switch
        {
            DataQuality.Good => "[green]Good[/]",
            DataQuality.Uncertain => "[yellow]Uncertain[/]",
            _ => "[red]Bad[/]",
        };

        table.AddRow(
            Markup.Escape(point.Path),
            Markup.Escape(Format(point.Value)),
            quality,
            point.SourceTimestamp.ToLocalTime().ToString("HH:mm:ss.fff")
        );
    }

    AnsiConsole.Write(table);
}

static int CountNodes(IReadOnlyList<DataSourceNode> nodes) => nodes.Sum(node => 1 + CountNodes(node.Children));

static string Describe(IResult result) =>
    $"{result.Status} {string.Join("; ", result.Errors)}";

static string Format(object? value) =>
    value switch
    {
        null => "<null>",
        string s => $"\"{s}\"",
        // Structures and arrays: dictionaries, nested arrays and JSON elements.
        _ when value is not IFormattable => JsonSerializer.Serialize(value, JsonOptions.Indented),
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
    Refresh,
    Quit,
}

internal sealed record MenuItem(string Label, MenuAction Action, DataSourceNode? Node = null);

internal static class JsonOptions
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
