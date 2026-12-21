using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt;

/// <summary>
/// The <c>search_tools</c> meta-tool: lets an agent describe a task in plain words and get back
/// the best-matching tools from the catalog, ranked by <see cref="McpToolIndex"/>.
/// </summary>
/// <remarks>
/// Implemented as a direct <see cref="McpServerTool"/> subclass with a hand-built input schema
/// and a <see cref="Utf8JsonWriter"/> response, instead of <c>McpServerTool.Create(Delegate)</c>,
/// whose AIFunctionFactory path relies on reflection and is not trim/AOT safe. Usually registered
/// through <see cref="McpToolSearchExtensions.WithToolSearch"/>.
/// </remarks>
public sealed class McpToolSearchTool : McpServerTool
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // The response goes to a model, not into HTML: keep non-ASCII text (and quotes in
        // descriptions) readable instead of spending tokens on \uXXXX escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly McpToolIndex _index;
    private readonly int _maxResults;
    private readonly ToolSearchMode _mode;
    private readonly McpToolSearchSessions? _sessions;

    /// <summary>Creates the meta-tool over a prebuilt index.</summary>
    /// <param name="index">The catalog to search.</param>
    /// <param name="options">Tool name, result cap and optional description override.</param>
    /// <exception cref="ArgumentException"><see cref="McpToolSearchOptions.ToolName"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="McpToolSearchOptions.MaxResults"/> is outside 1..<see cref="McpToolSearchOptions.MaxResultsCap"/>.
    /// </exception>
    /// <remarks>
    /// A tool built here in <see cref="ToolSearchMode.Dynamic"/> mode searches like
    /// <see cref="ToolSearchMode.SearchOnly"/>: the per-session lists exist only when the tool
    /// is registered through <see cref="McpToolSearchExtensions.WithToolSearch"/>.
    /// </remarks>
    public McpToolSearchTool(McpToolIndex index, McpToolSearchOptions options)
        : this(index, options, sessions: null)
    {
    }

    // Dynamic mode (#29): WithToolSearch passes the per-session sets that found tools join.
    internal McpToolSearchTool(McpToolIndex index, McpToolSearchOptions options, McpToolSearchSessions? sessions)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ToolName, nameof(options));
        if (options.MaxResults < 1 || options.MaxResults > McpToolSearchOptions.MaxResultsCap)
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxResults,
                $"McpToolSearchOptions.MaxResults must be between 1 and {McpToolSearchOptions.MaxResultsCap}.");

        _index = index;
        _maxResults = options.MaxResults;
        _mode = options.Mode;
        _sessions = options.Mode == ToolSearchMode.Dynamic ? sessions : null;

        ProtocolTool = new Tool
        {
            Name = options.ToolName,
            Title = "Search tools",
            Description = options.Description ?? DefaultDescription(index.Count, options),
            InputSchema = BuildInputSchema(_maxResults),
            Annotations = new ToolAnnotations
            {
                Title = "Search tools",
                ReadOnlyHint = true,
                DestructiveHint = false,
                IdempotentHint = true,
                OpenWorldHint = false,
            },
        };
    }

    /// <inheritdoc />
    public override Tool ProtocolTool { get; }

    // Dynamic mode's per-session sets; null in the other modes. For tests.
    internal McpToolSearchSessions? Sessions => _sessions;

    /// <inheritdoc />
    public override IReadOnlyList<object> Metadata { get; } = Array.Empty<object>();

    /// <inheritdoc />
    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        var telemetry = new SearchTelemetry(_mode);
        var outcome = "error";
        var count = 0;
        try
        {
            ArgumentNullException.ThrowIfNull(request);
            var args = request.Params?.Arguments;

            string? query = null;
            if (args is not null && args.TryGetValue("query", out var q) && q.ValueKind == JsonValueKind.String)
                query = q.GetString();

            if (string.IsNullOrWhiteSpace(query))
                return Text(
                    "Missing required argument 'query': describe the task in plain words, e.g. \"cancel an order\".",
                    isError: true);

            int? limit = null;
            if (args!.TryGetValue("limit", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var parsed))
                limit = parsed;

            // Search-only mode: the agent has not seen the tools in tools/list, so each result
            // carries the registered tool's inputSchema.
            var registered = _mode is ToolSearchMode.SearchOnly or ToolSearchMode.Dynamic
                ? request.Server?.ServerOptions.ToolCollection : null;
            var json = Search(query, limit, registered, out var found);

            // Dynamic mode: the found tools join this session's tools/list. Only hidden catalog tools
            // that are registered on the server can join. The notification goes out through the
            // request's server, which is bound to this request's transport, ahead of the result.
            if (_sessions is not null && registered is not null && request.Server is { } server &&
                _sessions.Discover(server.SessionId, found, name => registered.TryGetPrimitive(name, out _)))
            {
                await server.SendNotificationAsync(NotificationMethods.ToolListChangedNotification, cancellationToken)
                    .ConfigureAwait(false);
            }

            var result = Text(json, isError: false);
            count = found.Count;
            outcome = "success";
            return result;
        }
        catch (OperationCanceledException)
        {
            outcome = "canceled";
            throw;
        }
        finally
        {
            telemetry.Finish(outcome, count);
        }
    }

    /// <summary>
    /// Runs a search and returns the compact JSON the tool sends to the model:
    /// <c>{"query":"...","results":[{"name","title","description","score","readOnly","destructive","parameters":[...]}]}</c>,
    /// best match first, with <c>score</c> rounded to three decimals.
    /// </summary>
    /// <param name="query">A plain-language description of the task.</param>
    /// <param name="limit">Number of results; clamped to 1..<see cref="McpToolSearchOptions.MaxResults"/>.
    /// Null uses <see cref="McpToolSearchOptions.MaxResults"/>.</param>
    public string Search(string query, int? limit = null) => Search(query, limit, tools: null);

    /// <summary>
    /// Runs a search like <see cref="Search(string, int?)"/>, and adds to each result the
    /// <c>inputSchema</c> of the tool with the same name in <paramref name="tools"/>, so the
    /// caller can invoke it without having seen it in <c>tools/list</c>. Results whose tool is
    /// not in <paramref name="tools"/> carry no <c>inputSchema</c>. In
    /// <see cref="ToolSearchMode.SearchOnly"/> and <see cref="ToolSearchMode.Dynamic"/> mode the meta-tool passes the server's
    /// <c>McpServerOptions.ToolCollection</c> here.
    /// </summary>
    /// <param name="query">A plain-language description of the task.</param>
    /// <param name="limit">Number of results; clamped to 1..<see cref="McpToolSearchOptions.MaxResults"/>.
    /// Null uses <see cref="McpToolSearchOptions.MaxResults"/>.</param>
    /// <param name="tools">The tools registered on the server, or null to leave schemas out.</param>
    public string Search(string query, int? limit, McpServerPrimitiveCollection<McpServerTool>? tools)
    {
        var telemetry = new SearchTelemetry(_mode);
        var outcome = "error";
        var count = 0;
        try
        {
            var json = Search(query, limit, tools, out var found);
            count = found.Count;
            outcome = "success";
            return json;
        }
        catch (OperationCanceledException)
        {
            outcome = "canceled";
            throw;
        }
        finally
        {
            telemetry.Finish(outcome, count);
        }
    }

    private string Search(
        string query, int? limit, McpServerPrimitiveCollection<McpServerTool>? tools, out IReadOnlyList<string> found)
    {
        var top = Math.Clamp(limit ?? _maxResults, 1, _maxResults);
        var matches = _index.Search(query, top);
        var names = new string[matches.Count];
        for (var i = 0; i < names.Length; i++)
            names[i] = matches[i].Tool.Name;
        found = names;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("query", query);
            writer.WriteStartArray("results");
            foreach (var match in matches)
            {
                var tool = match.Tool;
                writer.WriteStartObject();
                writer.WriteString("name", tool.Name);
                writer.WriteString("title", tool.Title ?? string.Empty);
                if (tool.Description is null)
                    writer.WriteNull("description");
                else
                    writer.WriteString("description", tool.Description);
                writer.WriteNumber("score", Math.Round(match.Score, 3, MidpointRounding.AwayFromZero));
                writer.WriteBoolean("readOnly", tool.ReadOnly);
                writer.WriteBoolean("destructive", tool.Destructive);
                writer.WriteStartArray("parameters");
                foreach (var p in tool.Parameters ?? [])
                    writer.WriteStringValue(p);
                writer.WriteEndArray();
                if (tools is not null && tools.TryGetPrimitive(tool.Name, out var registered))
                {
                    writer.WritePropertyName("inputSchema");
                    registered.ProtocolTool.InputSchema.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static CallToolResult Text(string text, bool isError) => new()
    {
        Content = [new TextContentBlock { Text = text }],
        IsError = isError ? true : null,
    };

    private static string DefaultDescription(int toolCount, McpToolSearchOptions options)
    {
        const string Examples =
            "Pass the task in plain words (e.g. \"cancel an order\", \"list unpaid invoices\", \"who bought this\"); ";
        const string Matching =
            "Matching is by keyword (no typo correction): if nothing fits, retry with synonyms or fewer words.";

        if (options.Mode == ToolSearchMode.Dynamic)
        {
            var orCall = options.EnableCallTool
                ? $", through {options.CallToolName}(name, arguments)"
                : string.Empty;
            return $"This server has {toolCount} tools; most are not listed, so call this FIRST to find the " +
                "one for the task instead of guessing. " + Examples +
                "you get the best-matching tools ranked by relevance, each with its inputSchema and whether " +
                "it is read-only or destructive. The tools found are also added to your tool list (the " +
                "server sends notifications/tools/list_changed). Call the chosen tool by its name" + orCall +
                " or from the refreshed list. " + Matching;
        }

        if (options.Mode != ToolSearchMode.SearchOnly)
            return $"Find the right tool for a task among this server's {toolCount} tools. Call this FIRST " +
                "whenever you are unsure which tool fits the user's request, instead of guessing from names. " +
                Examples +
                "you get the best-matching tools ranked by relevance, with their parameters and whether they " +
                "are read-only or destructive. Then call the chosen tool directly. " + Matching;

        var call = options.EnableCallTool
            ? $"Call the chosen tool directly by its name, or through {options.CallToolName}(name, arguments) if you can only call listed tools. "
            : "Then call the chosen tool directly by its name, even though it is not in the tool list. ";
        return $"This server has {toolCount} tools; most are not listed, so call this FIRST to find the " +
            "one for the task instead of guessing. " + Examples +
            "you get the best-matching tools ranked by relevance, each with its inputSchema (the " +
            "arguments it takes) and whether it is read-only or destructive. " + call + Matching;
    }

    // Hand-built JSON Schema: no reflection-based schema generation (AOT/trim safe).
    private static JsonElement BuildInputSchema(int maxResults)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "object");
            w.WriteStartObject("properties");

            w.WriteStartObject("query");
            w.WriteString("type", "string");
            w.WriteString("description",
                "What you want to do, in plain words, e.g. \"refund an invoice\" or \"list customers\".");
            w.WriteEndObject();

            w.WriteStartObject("limit");
            w.WriteString("type", "integer");
            w.WriteNumber("minimum", 1);
            w.WriteNumber("maximum", maxResults);
            w.WriteString("description", $"Maximum number of tools to return (default {maxResults}).");
            w.WriteEndObject();

            w.WriteEndObject();
            w.WriteStartArray("required");
            w.WriteStringValue("query");
            w.WriteEndArray();
            w.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(ms.ToArray());
        return doc.RootElement.Clone();
    }
}
