using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace McpIt.Tool;

/// <summary>Reads project declarations and NuGet's existing restore inventory without evaluating MSBuild.</summary>
public static class ProjectChecks
{
    private const string Restore = "Run dotnet restore for this project and check obj/project.assets.json.";
    private const string Docs = "Set <GenerateDocumentationFile>true</GenerateDocumentationFile> in a PropertyGroup so the generator can read XML summaries.";
    private const string Generator = "Use the McpIt package or reference McpIt.Generator.csproj with OutputItemType=\"Analyzer\" and ReferenceOutputAssembly=\"false\".";

    public static IEnumerable<Finding> Inspect(string project)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(project))!);
        var elements = new List<XElement>();
        try
        {
            for (var parent = directory; parent != null; parent = parent.Parent)
            {
                var props = Path.Combine(parent.FullName, "Directory.Build.props");
                if (!File.Exists(props)) continue;
                elements.AddRange(XDocument.Load(props).Descendants());
                break; // Only the nearest Directory.Build.props is imported automatically.
            }
            elements.AddRange(XDocument.Load(project).Descendants());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return [new Finding("MCPD001", "error", $"Cannot read project configuration: {ex.Message}",
                "Check the project and Directory.Build.props for readable, well-formed XML.")];
        }

        var packages = elements.Where(e => Is(e, "PackageReference") && Same(Include(e), "McpIt")).ToList();
        var references = elements.Where(e => Is(e, "ProjectReference")).ToList();
        var runtime = references.FirstOrDefault(e => Same(FileName(e), "McpIt.csproj"));
        var generator = references.FirstOrDefault(e => Same(FileName(e), "McpIt.Generator.csproj")
            && Same(Value(e, "OutputItemType"), "Analyzer"));
        var assets = ReadAssets(Path.Combine(directory.FullName, "obj", "project.assets.json"));
        var imported = elements.Any(e => Is(e, "Import") ||
            ((Is(e, "PackageReference") || Is(e, "ProjectReference")) && Include(e).Contains("$(")));

        Finding reference;
        if (packages.Count == 0 && runtime is null)
            reference = new("MCPD001", assets.Runtime || imported ? "warning" : "error",
                "No direct McpIt package or project reference found.",
                "Check imported references or add McpIt with dotnet add package McpIt.");
        else if (packages.Count > 1 || (packages.Count > 0 && runtime != null) || Conditional(packages.FirstOrDefault() ?? runtime!))
            reference = new("MCPD001", "warning", "McpIt references are conditional or duplicated.",
                "Verify one active McpIt reference per target framework.");
        else if (packages.Count > 0 && Excludes(packages[0], "compile") ||
                 runtime != null && Same(Value(runtime, "ReferenceOutputAssembly"), "false"))
            reference = new("MCPD001", "error", "The McpIt reference excludes compilation.",
                "Include compile assets or enable ReferenceOutputAssembly.");
        else
            reference = new("MCPD001", "pass", "Found a direct McpIt reference.");

        Finding analyzer;
        if (generator != null)
            analyzer = Conditional(generator)
                ? new("MCPD002", "warning", "The McpIt generator project reference is conditional.", "Check its condition for every target framework.")
                : new("MCPD002", "pass", "McpIt.Generator is referenced as an analyzer.");
        else if (packages.Count > 0 && packages.All(p => Excludes(p, "analyzers")))
            analyzer = new("MCPD002", packages.Any(Conditional) ? "warning" : "error",
                "McpIt analyzer assets are excluded.", "Remove analyzers from ExcludeAssets and include analyzers in any IncludeAssets list.");
        else if (assets.Generator && packages.Count > 0)
            analyzer = new("MCPD002", "pass", "Restored McpIt includes the source generator analyzer.");
        else if (packages.Count > 0 && !assets.Runtime)
            analyzer = new("MCPD002", "warning", "Cannot confirm the McpIt analyzer from restore data.", Restore);
        else if (packages.Count > 0 && assets.Files)
            analyzer = new("MCPD002", "error", "Restored McpIt has no bundled McpIt.Generator.dll.", "Check the McpIt package version. " + Restore);
        else
            analyzer = new("MCPD002", runtime != null && !imported && !Conditional(runtime) ? "error" : "warning",
                "No McpIt generator analyzer could be confirmed.", Generator);

        var setting = elements.LastOrDefault(e => e.Parent?.Name.LocalName == "PropertyGroup" &&
            (Is(e, "GenerateDocumentationFile") || Is(e, "DocumentationFile")));
        var enabled = setting != null && !Conditional(setting) &&
            (Is(setting, "GenerateDocumentationFile") ? Same(setting.Value, "true") : !string.IsNullOrWhiteSpace(setting.Value));
        Finding docs = enabled
            ? new("MCPD003", "pass", "XML documentation generation is configured.")
            : new("MCPD003", "warning", "XML documentation generation is disabled or could not be confirmed.", Docs);
        return [reference, analyzer, docs];
    }

    private static bool Same(string a, string b) => a.Trim().Equals(b, StringComparison.OrdinalIgnoreCase);
    private static bool Is(XElement e, string name) => Same(e.Name.LocalName, name);
    private static string Include(XElement e) => e.Attribute("Include")?.Value.Trim() ?? "";
    private static string FileName(XElement e) => Path.GetFileName(Include(e).Replace('\\', '/'));
    private static string Value(XElement e, string key) =>
        e.Attribute(key)?.Value ?? e.Elements().FirstOrDefault(c => Is(c, key))?.Value ?? "";
    private static bool Conditional(XElement e) =>
        e.AncestorsAndSelf().Any(a => a.Attribute("Condition") != null || Is(a, "Choose"));

    private static bool Excludes(XElement package, string asset)
    {
        bool Contains(string list) => list.Split(';', ',').Any(s => Same(s, asset) || Same(s, "all"));
        var include = Value(package, "IncludeAssets");
        return Contains(Value(package, "ExcludeAssets")) ||
            (include.Length > 0 && !include.Contains("$(") && !Contains(include));
    }

    private static (bool Runtime, bool Files, bool Generator) ReadAssets(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("libraries", out var libraries)) return default;
            foreach (var entry in libraries.EnumerateObject())
            {
                if (!entry.Name.StartsWith("McpIt/", StringComparison.OrdinalIgnoreCase)) continue;
                if (!entry.Value.TryGetProperty("files", out var files)) return (true, false, false);
                return (true, true, files.EnumerateArray().Any(f =>
                {
                    var file = f.GetString()?.Replace('\\', '/');
                    return file != null && file.StartsWith("analyzers/", StringComparison.OrdinalIgnoreCase)
                        && Same(Path.GetFileName(file), "McpIt.Generator.dll");
                }));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // An incomplete restore is inconclusive, not proof of a missing analyzer.
        }
        return default;
    }
}
