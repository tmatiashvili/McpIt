using McpIt.TokenReport;

const string usage = """
mcp-token-report - offline MCP tools/list token-cost analyzer

Usage:
  mcp-token-report <source> [--markdown] [--budget N]

<source> is either:
  - a path to a tools/list JSON file, or
  - a URL to a running MCP server endpoint (e.g. http://localhost:5199/mcp),
    which is queried with a tools/list request.

Options:
  --markdown      Render the report as Markdown instead of plain text.
  --budget N      Fail (exit 1) when the total token cost exceeds N tokens.

Token counts are an OFFLINE heuristic estimate (no network for tokenizing, ~±20%).
""";

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine(usage);
    return args.Length == 0 ? 1 : 0;
}

var source = args[0];
var markdown = false;
int? budget = null;

for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--markdown":
            markdown = true;
            break;
        case "--budget":
            if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out var b))
            {
                Console.Error.WriteLine("error: --budget requires an integer argument.");
                return 1;
            }
            budget = b;
            i++;
            break;
        default:
            Console.Error.WriteLine($"error: unknown argument '{args[i]}'.");
            Console.Error.WriteLine(usage);
            return 1;
    }
}

IReadOnlyList<ToolDescriptor> tools;
var isUrl = source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
         || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

if (isUrl)
{
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var http = new HttpClient();
        tools = await LiveInventory.ReadAsync(new Uri(source), http, timeout.Token);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"error: could not query MCP server '{source}': {ex.Message}");
        return 1;
    }
}
else
{
    if (!File.Exists(source))
    {
        Console.Error.WriteLine($"error: file not found: {source}");
        return 1;
    }

    try
    {
        tools = ToolListParser.Parse(File.ReadAllText(source));
    }
    catch (System.Text.Json.JsonException ex)
    {
        Console.Error.WriteLine($"error: invalid tools/list: {ex.Message}");
        return 1;
    }
    catch (IOException ex)
    {
        Console.Error.WriteLine($"error: could not read file: {ex.Message}");
        return 1;
    }
}

var report = TokenReporter.Analyze(tools, new HeuristicTokenizer());

Console.WriteLine(markdown ? ReportRenderer.RenderMarkdown(report) : ReportRenderer.RenderText(report));

if (TokenReporter.ExceedsBudget(report, budget))
{
    Console.Error.WriteLine(
        $"error: token budget exceeded: {report.TotalTokens} tokens > budget of {budget} tokens.");
    return 1;
}

return 0;
