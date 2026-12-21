using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace McpIt.Tool;

/// <summary>Syntax-only checks for a typical HTTP host. Registration may live in another assembly.</summary>
public static class SourceChecks
{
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
}
