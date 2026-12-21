using System.Net;
using ModelContextProtocol.Client;

namespace McpIt.Tool;

/// <summary>Checks the inventory visible to an MCP client without invoking any tools.</summary>
public static class EndpointChecks
{
    /// <summary>Initializes an HTTP session and inspects every page of tools/list.</summary>
    public static async Task<IReadOnlyList<Finding>> InspectAsync(
        Uri endpoint, HttpClient http, CancellationToken cancellationToken)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https") || endpoint.UserInfo.Length != 0)
            return [new("MCPD200", "error", "Invalid MCP endpoint.",
                "Use an absolute HTTP or HTTPS URL without embedded credentials.")];

        var initialized = false;
        try
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false
            }, http);
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
            initialized = true;
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            if (tools.Count == 0)
                return [new("MCPD201", "warning", "The server advertised 0 tools.",
                    "Check [McpTool] annotations, WithToolsFromAssembly() registration and discovery filters.")];

            var findings = new List<Finding>
            {
                new("MCPD201", "pass", $"Advertised tools: {tools.Count}.")
            };
            var names = tools.Select(t => t.ProtocolTool.Name).ToArray();
            var duplicates = names.GroupBy(n => n, StringComparer.Ordinal).Count(g => g.Count() > 1);
            if (duplicates > 0)
                findings.Add(new("MCPD202", "error", $"Duplicate tool names: {duplicates}.",
                    "Assign unique [McpTool(Name = ...)] values and check for repeated registrations."));

            var missing = tools.Count(t => string.IsNullOrWhiteSpace(t.ProtocolTool.Description));
            if (missing > 0)
                findings.Add(new("MCPD203", "warning", $"Tools without a description: {missing}.",
                    "Add [Description] or XML summaries with GenerateDocumentationFile enabled."));

            if (names.Contains("search_tools", StringComparer.Ordinal))
                findings.Add(new("MCPD204", "pass",
                    "search_tools is available. SearchOnly or Dynamic mode can hide additional tools. Only advertised tools were inspected."));
            return findings;
        }
        catch (Exception ex)
        {
            // URLs, response bodies, tool metadata and exception text may contain credentials.
            for (Exception? cause = ex; cause != null; cause = cause.InnerException)
            {
                if (cause is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden })
                    return [new("MCPD205", "error", "The server denied discovery access.",
                        "Check authentication and permission to list tools.")];
                if (cause is OperationCanceledException or TimeoutException)
                    return [new("MCPD206", "error", "MCP discovery timed out or was canceled.",
                        "Check server availability and network connectivity.")];
            }

            return initialized
                ? [new("MCPD207", "error", "MCP tools/list failed.",
                    "Check tool registration, permissions and server logs for tools/list errors.")]
                : [new("MCPD208", "error", "MCP initialization failed.",
                    "Check the server address, /mcp route, HTTP transport and authentication.")];
        }
    }
}
