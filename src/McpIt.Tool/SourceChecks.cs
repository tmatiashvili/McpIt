using System.IO.Enumeration;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace McpIt.Tool;

/// <summary>Syntax-only checks for a typical HTTP host. Registration may live in another assembly.</summary>
public static class SourceChecks
{
    /// <summary>Scans project sources, respecting static, project-relative Compile removals.</summary>
    public static IEnumerable<Finding> InspectProject(string project)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(project))!;
        var removals = new List<string[]>();
        var uncertain = false;
        foreach (var item in XDocument.Load(project).Descendants().Where(e =>
                     e.Name.LocalName == "Compile" && e.Parent?.Name.LocalName == "ItemGroup"))
        {
            if (item.Attribute("Remove") is not { } remove) continue;
            if (item.AncestorsAndSelf().Any(e => e.Attribute("Condition") != null ||
                e.Name.LocalName is "Choose" or "Target"))
            {
                uncertain = true;
                continue;
            }

            foreach (var glob in remove.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var normalized = glob.Replace('\\', '/');
                var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
                if (normalized.StartsWith('/') || normalized.Contains(':') || normalized.Contains("$(") ||
                    normalized.Contains("@(") || normalized.Contains('%') || parts.Contains(".."))
                {
                    uncertain = true;
                    continue;
                }
                removals.Add(parts);
            }
        }

        if (uncertain)
            yield return new Finding("MCPD108", "warning", "Some Compile removals could not be evaluated without MSBuild.",
                "Check conditional or computed exclusions against the active build configuration.");

        var included = SourceFiles(root).Where(file =>
        {
            if (removals.Count == 0) return true;
            var path = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar);
            return !removals.Any(pattern => Matches(pattern, path));
        });
        foreach (var finding in Inspect(included.ToArray())) yield return finding;
    }

    // Match individual path segments so * never crosses directories and ** matches zero or more.
    private static bool Matches(string[] pattern, string[] path)
    {
        var matches = new bool[path.Length + 1];
        matches[0] = true;
        foreach (var part in pattern)
        {
            if (part == "**")
            {
                for (var i = 1; i <= path.Length; i++) matches[i] |= matches[i - 1];
                continue;
            }
            for (var i = path.Length; i > 0; i--)
                matches[i] = matches[i - 1] && FileSystemName.MatchesSimpleExpression(part, path[i - 1], OperatingSystem.IsWindows());
            matches[0] = false;
        }
        return matches[path.Length];
    }

    public static IEnumerable<Finding> Inspect(IReadOnlyList<string> files)
    {
        var calls = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        var warnings = new List<Finding>();
        foreach (var file in files)
        {
            string source;
            try
            {
                source = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add(new Finding("MCPD107", "warning", $"Could not read {file}.",
                    "Check the file path and read permissions, then rerun doctor."));
                continue;
            }

            var tree = CSharpSyntaxTree.ParseText(source, path: file);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                if (node is InvocationExpressionSyntax invocation)
                {
                    var method = invocation.Expression switch
                    {
                        MemberAccessExpressionSyntax access => access.Name,
                        MemberBindingExpressionSyntax binding => binding.Name,
                        SimpleNameSyntax simple => simple,
                        _ => null
                    };
                    if (method is not null)
                        calls.Add(method.Identifier.ValueText);
                }
                // A controller-level attribute sets defaults without exposing an action.
                else if (node is AttributeSyntax attribute &&
                    attribute.Parent?.Parent is MethodDeclarationSyntax or LambdaExpressionSyntax or LocalFunctionStatementSyntax &&
                    attribute.Name.GetLastToken().ValueText is "McpTool" or "McpToolAttribute")
                {
                    count++;
                }
            }
        }

        foreach (var warning in warnings)
            yield return warning;

        yield return Check("MCPD101", "AddMcpServer", "Call builder.Services.AddMcpServer() before building the app.");
        yield return Check("MCPD102", "WithHttpTransport", "Chain .WithHttpTransport() on the MCP server builder for HTTP.");
        var registration = new[] { "WithToolsFromAssembly", "WithTools", "WithTool" }.FirstOrDefault(calls.Contains);
        yield return registration is not null
            ? new Finding("MCPD103", "pass", $"Found {registration}() in source.")
            : new Finding("MCPD103", "warning", "No standard tool registration found in source.",
                "Chain .WithToolsFromAssembly() or register generated tools explicitly with .WithTools<T>().");
        yield return Check("MCPD104", "AddMcpEndpoints", "Call builder.Services.AddMcpEndpoints() to register the endpoint invoker.");
        yield return Check("MCPD105", "MapMcp", "Map the HTTP endpoint with app.MapMcp(\"/mcp\") before app.Run().");
        yield return count > 0
            ? new Finding("MCPD106", "pass", $"Found {count} [McpTool] annotations on methods or lambdas.")
            : new Finding("MCPD106", "warning", "No [McpTool] annotations found on methods or lambdas.",
                "Annotate an action or minimal API handler with [McpTool]. Controller attributes only set defaults.");

        Finding Check(string code, string method, string fix) => calls.Contains(method)
            ? new Finding(code, "pass", $"Found {method}() in source.")
            : new Finding(code, "warning", $"No {method}() call found in source.", fix);
    }

    private static IEnumerable<string> SourceFiles(string root)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden,
            IgnoreInaccessible = false
        };
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", options))
            yield return file;
        foreach (var directory in Directory.EnumerateDirectories(root, "*", options))
        {
            if (Path.GetFileName(directory) is "bin" or "obj" or "node_modules" ||
                Directory.EnumerateFiles(directory, "*.csproj").Any()) continue;
            foreach (var file in SourceFiles(directory)) yield return file;
        }
    }
}
