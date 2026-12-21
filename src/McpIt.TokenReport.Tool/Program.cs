using System.Text.Json;
using McpIt.TokenReport;

const string usage = """
mcp-token-report - MCP tools/list token-cost analyzer

Usage:
  mcp-token-report <source> [--markdown | --json] [--budget N] [--snapshot FILE]
                   [--baseline FILE [--max-increase N] [--fail-on-schema-change] [--fail-on-breaking-change]]

<source> is a tools/list JSON file or a running MCP server URL (e.g. http://localhost:5199/mcp).

Options:
  --markdown               Render the report and comparison as Markdown.
  --json                   Render the report or comparison as JSON.
  --budget N               Fail when the current total exceeds N tokens.
  --snapshot FILE          Save the current inventory after all checks pass.
                           Use a different path from the source and baseline.
  --baseline FILE          Compare against a saved inventory.
  --max-increase N         Fail if total tokens increase by more than N (requires --baseline).
  --fail-on-schema-change  Fail on schema changes (requires --baseline).
  --fail-on-breaking-change  Fail on incompatible contracts (requires --baseline).

Limits are nonnegative integers. Errors and failed checks return exit code 1.
Token counts are an offline heuristic estimate (no network for tokenizing, ~±20%).
""";

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine(usage);
    return args.Length == 0 ? 1 : 0;
}

var source = args[0];
var markdown = false;
var json = false;
var failOnBreakingChange = false;
var failOnSchemaChange = false;
int? budget = null, maxIncrease = null;
string? snapshot = null, baseline = null;

for (var i = 1; i < args.Length; i++)
{
    var option = args[i];
    switch (option)
    {
        case "--json":
            json = true;
            break;
        case "--fail-on-breaking-change":
            failOnBreakingChange = true;
            break;
        case "--markdown":
            markdown = true;
            break;
        case "--fail-on-schema-change":
            failOnSchemaChange = true;
            break;
        case "--baseline":
        case "--snapshot":
            if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                return Error($"{option} requires a file path.");
            if (option == "--baseline") baseline = args[i];
            else snapshot = args[i];
            break;
        case "--budget":
        case "--max-increase":
            if (++i >= args.Length || !int.TryParse(args[i], out var limit) || limit < 0)
                return Error($"{option} requires a nonnegative integer.");
            if (option == "--budget") budget = limit;
            else maxIncrease = limit;
            break;
        default:
            return Error($"unknown argument '{option}'.\n{usage}");
    }
}

if (json && markdown)
    return Error("--json and --markdown are mutually exclusive.");
if (baseline is null && failOnBreakingChange)
    return Error("--fail-on-breaking-change requires --baseline FILE.");
if (baseline is null && (maxIncrease.HasValue || failOnSchemaChange))
    return Error("--max-increase and --fail-on-schema-change require --baseline FILE.");

var isUrl = source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
         || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

try
{
    if (snapshot is not null)
    {
        var output = CanonicalPath(snapshot);
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if ((!isUrl && output.Equals(CanonicalPath(source), comparison)) ||
            (baseline is not null && output.Equals(CanonicalPath(baseline), comparison)))
            return Error("snapshot must differ from the source and baseline.");
    }

    IReadOnlyList<ToolDescriptor> tools;
    if (isUrl)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var http = new HttpClient();
        tools = await LiveInventory.ReadAsync(new Uri(source), http, timeout.Token);
    }
    else
    {
        tools = ReadInventory(source);
    }

    var tokenizer = new HeuristicTokenizer();
    int currentTokens;

    var failed = false;
    if (baseline is not null)
    {
        var changes = ToolComparison.Compare(ReadInventory(baseline), tools, tokenizer);
        currentTokens = changes.CurrentTokens;
        Console.WriteLine(json ? changes.RenderJson() : changes.Render(markdown));
        if (failOnBreakingChange && changes.BreakingChanges.Count > 0)
        {
            Error("breaking tool changes detected.");
            failed = true;
        }
        if (maxIncrease is int allowed && changes.Delta > allowed)
        {
            Error($"token increase of {changes.Delta} exceeds the limit of {allowed}.");
            failed = true;
        }
        if (failOnSchemaChange && changes.HasSchemaChanges)
        {
            Error("tool schema changes detected.");
            failed = true;
        }
    }
    else
    {
        // Use the same key order for absolute budgets with and without a baseline.
        var report = TokenReporter.Analyze(tools.Select(t => t with
        {
            InputSchemaJson = ToolSnapshot.Canonicalize(t.InputSchemaJson)
        }), tokenizer);
        currentTokens = report.TotalTokens;
        Console.WriteLine(json ? JsonSerializer.Serialize(report, JsonSerializerOptions.Web)
            : markdown ? ReportRenderer.RenderMarkdown(report) : ReportRenderer.RenderText(report));
    }

    if (budget is int cap && currentTokens > cap)
        return Error($"token budget exceeded: {currentTokens} tokens > budget of {budget} tokens.");
    if (failed) return 1;

    if (snapshot is not null)
        WriteSnapshot(Path.GetFullPath(snapshot), ToolSnapshot.Serialize(tools));
    return 0;
}
catch (Exception ex)
{
    return Error(ex.Message);
}

static int Error(string message)
{
    Console.Error.WriteLine($"error: {message}");
    return 1;
}

static IReadOnlyList<ToolDescriptor> ReadInventory(string path)
{
    try
    {
        return ToolListParser.Parse(File.ReadAllText(path));
    }
    catch (System.Text.Json.JsonException ex)
    {
        throw new InvalidDataException($"invalid tools/list in '{path}': {ex.Message}", ex);
    }
}

// Resolve directory aliases as well as the file itself before comparing input and output paths.
static string CanonicalPath(string path)
{
    var full = Path.GetFullPath(path);
    var current = Path.GetPathRoot(full)!;
    foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
    {
        current = Path.Combine(current, part);
        FileSystemInfo entry = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
        if (entry.LinkTarget is not null)
            current = entry.ResolveLinkTarget(true)!.FullName;
    }
    return current;
}

static void WriteSnapshot(string path, string json)
{
    var temporary = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
    var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    try
    {
        using (stream)
        using (var writer = new StreamWriter(stream))
            writer.Write(json);
        File.Move(temporary, path, overwrite: true);
    }
    finally
    {
        File.Delete(temporary);
    }
}
