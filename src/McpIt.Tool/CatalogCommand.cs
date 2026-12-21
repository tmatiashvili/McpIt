using System.Text.Json;
using McpIt.TokenReport;

namespace McpIt.Tool;

internal static class CatalogCommand
{
    private const string Usage = """
        mcpit catalog export [--project path] [--output tools.json]
        mcpit catalog diff baseline.json current.json [--json] [--fail-on-breaking-change]
        Export builds and loads the project. Only use trusted projects.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args is ["--help" or "-h"] or ["export" or "diff", "--help" or "-h"])
        {
            stdout.WriteLine(Usage);
            return 0;
        }

        try
        {
            if (args is ["export", .. var options])
            {
                string? target = null, output = null;
                for (int i = 0; i < options.Length; i += 2)
                {
                    if (i + 1 >= options.Length || string.IsNullOrWhiteSpace(options[i + 1]) || options[i + 1].StartsWith('-'))
                        throw new ArgumentException(Usage);
                    switch (options[i])
                    {
                        case "--project" when target is null: target = options[i + 1]; break;
                        case "--output" when output is null: output = Path.GetFullPath(options[i + 1]); break;
                        default: throw new ArgumentException(Usage);
                    }
                }
                var project = Path.GetFullPath(target ?? ".");
                if (Directory.Exists(project))
                {
                    var files = Directory.GetFiles(project, "*.csproj");
                    if (files.Length != 1)
                        throw new ArgumentException("Specify one .csproj file with --project.");
                    project = files[0];
                }
                if (!File.Exists(project) || !project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Expected an existing .csproj file.");
                if (output?.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) == true)
                    throw new ArgumentException("Cannot overwrite a project file.");

                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                var catalog = await CatalogExporter.ExportAsync(project, timeout.Token);
                ToolListParser.Parse(catalog);
                if (output is null)
                    stdout.WriteLine(catalog);
                else
                {
                    var temp = Path.Combine(Path.GetDirectoryName(output)!, Path.GetRandomFileName());
                    try
                    {
                        await File.WriteAllTextAsync(temp, catalog);
                        File.Move(temp, output, overwrite: true);
                    }
                    finally { File.Delete(temp); }
                }
                return 0;
            }

            if (args is ["diff", var baseline, var current, .. var flags] &&
                !baseline.StartsWith('-') && !current.StartsWith('-') &&
                flags.All(f => f is "--json" or "--fail-on-breaking-change") &&
                flags.Distinct().Count() == flags.Length)
            {
                var before = await File.ReadAllTextAsync(baseline);
                var after = await File.ReadAllTextAsync(current);
                var comparison = ToolComparison.Compare(ToolListParser.Parse(before), ToolListParser.Parse(after), new HeuristicTokenizer());
                var metadata = MetadataChanges(before, after).ToArray();
                if (flags.Contains("--json"))
                {
                    using var report = JsonDocument.Parse(comparison.RenderJson());
                    stdout.WriteLine(JsonSerializer.Serialize(new { comparison = report.RootElement, metadata }, JsonSerializerOptions.Web));
                }
                else
                {
                    stdout.Write(comparison.Render(false));
                    foreach (var change in metadata)
                        stdout.WriteLine($"Metadata {JsonSerializer.Serialize(change.Tool)} changed {JsonSerializer.Serialize(change.Fields)}");
                }
                return flags.Contains("--fail-on-breaking-change") && comparison.BreakingChanges.Count > 0 ? 1 : 0;
            }
            throw new ArgumentException(Usage);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
            InvalidOperationException or JsonException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private sealed record MetadataChange(string Tool, string[] Fields);

    private static IEnumerable<MetadataChange> MetadataChanges(string before, string after)
    {
        static Dictionary<string, JsonElement> Index(JsonDocument document)
        {
            var root = document.RootElement;
            if (root.TryGetProperty("result", out var result)) root = result;
            return root.GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        }
        using var left = JsonDocument.Parse(before);
        using var right = JsonDocument.Parse(after);
        var latest = Index(right);
        foreach (var (name, old) in Index(left).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!latest.TryGetValue(name, out var tool)) continue;
            var fields = old.EnumerateObject().Concat(tool.EnumerateObject()).Select(p => p.Name)
                .Distinct(StringComparer.Ordinal)
                .Where(k => k is not ("name" or "description" or "inputSchema" or "outputSchema" or "estimatedTokens"))
                .Where(k => !old.TryGetProperty(k, out var a) || !tool.TryGetProperty(k, out var b) || !JsonElement.DeepEquals(a, b))
                .Order(StringComparer.Ordinal).ToArray();
            if (fields.Length > 0) yield return new(name, fields);
        }
    }
}
