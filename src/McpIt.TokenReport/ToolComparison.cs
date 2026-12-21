using System.Globalization;
using System.Text;
using System.Text.Json;

namespace McpIt.TokenReport;

/// <summary>Compares tool contracts independently of their listing costs.</summary>
public sealed class ToolComparison
{
    private sealed record Row(string Name, int Before, int After, string Changes);
    private readonly List<Row> _rows = [];

    private ToolComparison(int baselineTokens, int currentTokens)
    {
        BaselineTokens = baselineTokens;
        CurrentTokens = currentTokens;
    }

    public int BaselineTokens { get; }
    public int CurrentTokens { get; }
    public int Delta => CurrentTokens - BaselineTokens;

    /// <summary>Includes added and removed tools, but excludes description-only changes.</summary>
    public bool HasSchemaChanges { get; private set; }

    /// <summary>Detected contract incompatibilities in tool name order.</summary>
    public IReadOnlyList<BreakingChange> BreakingChanges { get; private init; } = [];

    public static ToolComparison Compare(IEnumerable<ToolDescriptor> baseline,
        IEnumerable<ToolDescriptor> current, ITokenizer tokenizer)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(tokenizer);

        var before = Index(baseline);
        var after = Index(current);
        var previous = TokenReporter.Analyze(before.Values, tokenizer);
        var latest = TokenReporter.Analyze(after.Values, tokenizer);
        var oldCosts = previous.Tools.ToDictionary(t => t.Name, t => t.TotalTokens, StringComparer.Ordinal);
        var newCosts = latest.Tools.ToDictionary(t => t.Name, t => t.TotalTokens, StringComparer.Ordinal);
        var result = new ToolComparison(previous.TotalTokens, latest.TotalTokens)
        {
            BreakingChanges = BreakingChangeDetector.Compare(before.Values, after.Values)
        };

        foreach (var name in before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var changes = new List<string>();
            var descriptionChanged = false;
            if (!before.TryGetValue(name, out var oldTool))
                changes.Add("added");
            else if (!after.TryGetValue(name, out var newTool))
                changes.Add("removed");
            else
            {
                if (oldTool.InputSchemaJson != newTool.InputSchemaJson)
                    changes.Add("input schema" + FirstPath(oldTool.InputSchemaJson, newTool.InputSchemaJson));
                if (oldTool.OutputSchemaJson != newTool.OutputSchemaJson)
                    changes.Add("output schema" + FirstPath(oldTool.OutputSchemaJson, newTool.OutputSchemaJson));
                descriptionChanged = oldTool.Description != newTool.Description;
            }

            result.HasSchemaChanges |= changes.Count != 0;
            if (descriptionChanged)
                changes.Add("description");
            if (changes.Count == 0)
                continue;
            result._rows.Add(new Row(name, oldCosts.GetValueOrDefault(name),
                newCosts.GetValueOrDefault(name), string.Join(", ", changes)));
        }

        return result;
    }

    private static Dictionary<string, ToolDescriptor> Index(IEnumerable<ToolDescriptor> tools)
    {
        var index = new Dictionary<string, ToolDescriptor>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            var canonical = tool with
            {
                InputSchemaJson = ToolSnapshot.Canonicalize(tool.InputSchemaJson),
                OutputSchemaJson = tool.OutputSchemaJson is { } output ? ToolSnapshot.Canonicalize(output) : null
            };
            if (!index.TryAdd(tool.Name, canonical))
                throw new JsonException($"Duplicate tool name '{tool.Name}'.");
        }
        return index;
    }

    // Follow the first changed object member. Arrays (required, enum, etc.) are reported as a unit.
    private static string FirstPath(string? before, string? after)
    {
        if (before is null || after is null)
            return before is null ? " added" : " removed";

        using var left = JsonDocument.Parse(before);
        using var right = JsonDocument.Parse(after);
        var a = left.RootElement;
        var b = right.RootElement;
        var path = new StringBuilder();
        while (a.ValueKind == JsonValueKind.Object && b.ValueKind == JsonValueKind.Object)
        {
            var keys = a.EnumerateObject().Select(p => p.Name)
                .Union(b.EnumerateObject().Select(p => p.Name), StringComparer.Ordinal)
                .Order(StringComparer.Ordinal);
            var key = keys.FirstOrDefault(k => !a.TryGetProperty(k, out var x) ||
                !b.TryGetProperty(k, out var y) || x.GetRawText() != y.GetRawText());
            if (key is null)
                break;
            path.Append('/').Append(key.Replace("~", "~0").Replace("/", "~1"));
            if (!a.TryGetProperty(key, out var nextA) || !b.TryGetProperty(key, out var nextB))
                break;
            a = nextA;
            b = nextB;
        }
        return path.Length == 0 ? "" : " " + path;
    }

    /// <summary>Renders token totals, changed tools and compatibility findings for automation.</summary>
    public string RenderJson() => JsonSerializer.Serialize(new
    {
        BaselineTokens, CurrentTokens, Delta, HasSchemaChanges, BreakingChanges, Tools = _rows
    }, JsonSerializerOptions.Web);

    public string Render(bool markdown)
    {
        static string Signed(int value) => value.ToString("+0;-0;0", CultureInfo.InvariantCulture);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Tokens: {BaselineTokens} → {CurrentTokens} (net {Signed(Delta)})\n\n");
        if (_rows.Count == 0)
            return text.Append("No tool changes.\n").ToString();

        text.Append(markdown
            ? "| Tool | Before | After | Delta | Changes |\n| --- | ---: | ---: | ---: | --- |\n"
            : "Tool  Before  After  Delta  Changes\n");
        foreach (var row in _rows)
        {
            var name = Cell(row.Name, markdown);
            var changes = Cell(row.Changes, markdown);
            var delta = Signed(row.After - row.Before);
            if (markdown)
                text.Append(CultureInfo.InvariantCulture, $"| {name} | {row.Before} | {row.After} | {delta} | {changes} |\n");
            else
                text.Append(CultureInfo.InvariantCulture, $"{name}  {row.Before}  {row.After}  {delta}  {changes}\n");
        }
        if (BreakingChanges.Count > 0)
        {
            text.Append(markdown
                ? "\n### Breaking changes\n\n| Tool | Path | Reason |\n| --- | --- | --- |\n"
                : "\nBreaking changes\nTool  Path  Reason\n");
            foreach (var change in BreakingChanges)
            {
                var tool = Cell(change.Tool, markdown);
                var path = Cell(change.Path, markdown);
                var reason = Cell(change.Reason, markdown);
                text.Append(markdown ? $"| {tool} | {path} | {reason} |\n" : $"{tool}  {path}  {reason}\n");
            }
        }
        return text.ToString();
    }

    private static string Cell(string value, bool markdown)
    {
        var cell = new StringBuilder();
        foreach (var c in value)
        {
            if (char.IsControl(c) || c is '\u2028' or '\u2029')
                cell.Append(' ');
            else if (markdown && @"\|`*_~[]<>&!".Contains(c))
                cell.Append(CultureInfo.InvariantCulture, $"&#{(int)c};");
            else
                cell.Append(c);
        }
        return cell.ToString();
    }
}
