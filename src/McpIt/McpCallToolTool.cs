using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt;

/// <summary>
/// The optional <c>call_tool(name, arguments)</c> meta-tool, for MCP clients that only call
/// tools they saw in <c>tools/list</c>. Enabled with
/// <see cref="McpToolSearchOptions.EnableCallTool"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="McpToolSearchExtensions.WithToolSearch"/> also installs a call-tool request filter
/// at the front of the server's filter pipeline. That filter rewrites a <c>call_tool</c> request
/// into a request for the named tool before any other filter runs, so filters, scope gates,
/// tracing and logging see the real tool, exactly as for a direct <c>tools/call</c>.
/// </para>
/// <para>
/// <see cref="InvokeAsync"/> is only reached when the filter is not installed (for example when
/// this tool is registered by hand). It then fails closed with a tool error: invoking the target
/// directly would skip the call-tool filters (authorization, scope gates) that a direct
/// <c>tools/call</c> of that tool runs through.
/// </para>
/// <para>Hand-built input schema; no reflection, trim and Native AOT safe.</para>
/// </remarks>
public sealed class McpCallToolTool : McpServerTool
{
    private readonly string _searchToolName;

    /// <summary>Creates the meta-tool.</summary>
    /// <param name="options">The tool search options; <see cref="McpToolSearchOptions.CallToolName"/>
    /// names this tool and <see cref="McpToolSearchOptions.ToolName"/> is referenced in its texts.</param>
    /// <exception cref="ArgumentException"><see cref="McpToolSearchOptions.CallToolName"/> is empty.</exception>
    public McpCallToolTool(McpToolSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.CallToolName, nameof(options));

        _searchToolName = options.ToolName;
        ProtocolTool = new Tool
        {
            Name = options.CallToolName,
            Title = "Call a tool",
            Description =
                $"Call any tool of this server by name, including tools that are not in the tool list. " +
                $"Find the tool and its inputSchema with {options.ToolName} first, then pass its name and " +
                "an arguments object that matches that schema. Returns the tool's own result.",
            InputSchema = BuildInputSchema(),
            // The target tool decides what happens, so claim nothing about safety.
            Annotations = new ToolAnnotations { Title = "Call a tool", ReadOnlyHint = false, DestructiveHint = true, OpenWorldHint = true },
        };
    }

    /// <inheritdoc />
    public override Tool ProtocolTool { get; }

    /// <inheritdoc />
    public override IReadOnlyList<object> Metadata { get; } = Array.Empty<object>();

    /// <inheritdoc />
    public override ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Fail closed: without the rewrite filter, calling the target here would bypass every
        // call-tool filter registered for it. Register this tool only through WithToolSearch.
        return new ValueTask<CallToolResult>(Error(
            $"{ProtocolTool.Name} is not available: it must be enabled through WithToolSearch " +
            $"(EnableCallTool = true). Call the tool found with {_searchToolName} by its own name instead."));
    }

    /// <summary>
    /// Rewrites a <c>call_tool</c> request in place into a request for the tool it names:
    /// <see cref="RequestContext{TParams}.Params"/> gets the target name and arguments (task and
    /// <c>_meta</c> are kept) and <see cref="RequestContext{TParams}.MatchedPrimitive"/> the
    /// target tool from the server's tool collection.
    /// </summary>
    /// <returns>True when rewritten; otherwise false with a tool error result for the caller.</returns>
    internal static bool TryRedirect(
        RequestContext<CallToolRequestParams> request, string callToolName, string searchToolName,
        out CallToolResult? error)
    {
        error = null;
        var args = request.Params?.Arguments;

        string? name = null;
        if (args is not null && args.TryGetValue("name", out var n) && n.ValueKind == JsonValueKind.String)
            name = n.GetString();

        var tools = request.Server?.ServerOptions.ToolCollection;
        if (string.IsNullOrWhiteSpace(name) ||
            string.Equals(name, callToolName, StringComparison.Ordinal) ||
            tools is null || !tools.TryGetPrimitive(name, out var target))
        {
            error = Error(string.IsNullOrWhiteSpace(name)
                ? $"Missing required argument 'name'. Find the tool with {searchToolName} first."
                : $"Unknown tool '{name}'. Find the right tool name with {searchToolName} first.");
            return false;
        }

        Dictionary<string, JsonElement>? targetArgs = null;
        if (args!.TryGetValue("arguments", out var a))
        {
            var element = a;
            // Some models send the arguments object as a JSON string; accept that too.
            if (a.ValueKind == JsonValueKind.String)
            {
                try
                {
                    using var doc = JsonDocument.Parse(a.GetString()!);
                    element = doc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    error = Error("'arguments' must be a JSON object matching the tool's inputSchema.");
                    return false;
                }
            }

            if (element.ValueKind == JsonValueKind.Object)
            {
                targetArgs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var p in element.EnumerateObject())
                    targetArgs[p.Name] = p.Value.Clone();
            }
            else if (element.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                error = Error("'arguments' must be a JSON object matching the tool's inputSchema.");
                return false;
            }
        }

        var original = request.Params!;
        request.Params = new CallToolRequestParams
        {
            Name = name!,
            Arguments = targetArgs,
            // Carried over so a task-augmented call_tool behaves like a task-augmented direct call.
#pragma warning disable MCPEXP001 // experimental SDK API (tasks); copying it through is all we do
            Task = original.Task,
#pragma warning restore MCPEXP001
            Meta = original.Meta,
        };
        request.MatchedPrimitive = target;
        return true;
    }

    /// <summary>
    /// The call-tool request filter installed by <see cref="McpToolSearchExtensions.WithToolSearch"/>.
    /// </summary>
    internal static McpRequestFilter<CallToolRequestParams, CallToolResult> Filter(string callToolName, string searchToolName) =>
        next => (request, cancellationToken) =>
        {
            if (!string.Equals(request.Params?.Name, callToolName, StringComparison.Ordinal))
                return next(request, cancellationToken);

            return TryRedirect(request, callToolName, searchToolName, out var error)
                ? next(request, cancellationToken)
                : new ValueTask<CallToolResult>(error!);
        };

    private static CallToolResult Error(string text) => new()
    {
        Content = [new TextContentBlock { Text = text }],
        IsError = true,
    };

    private static JsonElement BuildInputSchema()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "object");
            w.WriteStartObject("properties");

            w.WriteStartObject("name");
            w.WriteString("type", "string");
            w.WriteString("description", "The exact tool name, as returned by the search tool.");
            w.WriteEndObject();

            w.WriteStartObject("arguments");
            w.WriteString("type", "object");
            w.WriteString("description", "The tool's arguments, matching its inputSchema. Omit for a tool without arguments.");
            w.WriteBoolean("additionalProperties", true);
            w.WriteEndObject();

            w.WriteEndObject();
            w.WriteStartArray("required");
            w.WriteStringValue("name");
            w.WriteEndArray();
            w.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(ms.ToArray());
        return doc.RootElement.Clone();
    }
}
