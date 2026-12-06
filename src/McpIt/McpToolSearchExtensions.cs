using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt;

/// <summary>
/// Registers the <c>search_tools</c> meta-tool on an MCP server.
/// </summary>
public static class McpToolSearchExtensions
{
    /// <summary>
    /// Adds a <c>search_tools</c> meta-tool that ranks <paramref name="tools"/> against a
    /// plain-language task description, so an agent connected to an API with many tools can
    /// find the right one instead of guessing. The index is built once, here.
    /// </summary>
    /// <param name="builder">The MCP server builder from <c>AddMcpServer()</c>.</param>
    /// <param name="tools">The catalog to search, typically
    /// <c>McpIt.Generated.McpItToolCatalog.Tools</c>.</param>
    /// <param name="configure">Optional: rename the tool, change the result cap or override its
    /// description; switch to <see cref="ToolSearchMode.SearchOnly"/> so <c>tools/list</c> stops
    /// returning every tool, or to <see cref="ToolSearchMode.Dynamic"/> so each session's list
    /// also gains the tools it found; add the <c>call_tool</c> meta-tool.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <example>
    /// <code>
    /// builder.Services.AddMcpServer()
    ///     .WithHttpTransport()
    ///     .WithToolsFromAssembly()
    ///     .WithToolSearch(McpIt.Generated.McpItToolCatalog.Tools);
    /// </code>
    /// </example>
    /// <example>
    /// Search-only mode for a large API: <c>tools/list</c> returns <c>search_tools</c>,
    /// <c>call_tool</c> and <c>getProfile</c>; every other catalog tool is found by searching and
    /// still called by name.
    /// <code>
    /// .WithToolSearch(McpIt.Generated.McpItToolCatalog.Tools, o =>
    /// {
    ///     o.Mode = ToolSearchMode.SearchOnly;
    ///     o.AlwaysListed.Add("getProfile");
    ///     o.EnableCallTool = true;
    /// });
    /// </code>
    /// </example>
    /// <remarks>
    /// Trim and Native AOT safe: no reflection-based tool creation is involved. Search-only mode
    /// and <c>call_tool</c> add request filters to <c>McpServerOptions.Filters</c>, placed first
    /// in their pipelines.
    /// <para>
    /// Dynamic mode (1.8.0+) keeps one bounded set of found tools per live MCP session, keyed by
    /// the session id, registered when the SDK starts the session's run loop and dropped when it
    /// ends (it wraps <c>HttpServerTransportOptions.RunSessionHandler</c>); at most 10,000 sessions
    /// are tracked, and sessions beyond that get the search-only list. After a search that changes the set,
    /// <c>search_tools</c> sends <c>notifications/tools/list_changed</c> to that session. It also
    /// sets <c>tools.listChanged</c> in the server capabilities and validates that the HTTP
    /// transport is not stateless.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">A meta-tool name collides with a catalog tool,
    /// or <see cref="McpToolSearchOptions.AlwaysListed"/> names a tool that is not in the catalog.</exception>
    /// <exception cref="ArgumentOutOfRangeException">In dynamic mode,
    /// <see cref="McpToolSearchOptions.MaxDiscoveredTools"/> is outside
    /// 1..<see cref="McpToolSearchOptions.MaxDiscoveredToolsCap"/>.</exception>
    public static IMcpServerBuilder WithToolSearch(
        this IMcpServerBuilder builder,
        IReadOnlyList<McpToolDescriptor> tools,
        Action<McpToolSearchOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(tools);

        var options = new McpToolSearchOptions();
        configure?.Invoke(options);

        var catalogNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in tools)
        {
            if (t is not null)
                catalogNames.Add(t.Name);
        }

        if (catalogNames.Contains(options.ToolName))
            throw new InvalidOperationException(
                $"McpIt: the search meta-tool name '{options.ToolName}' collides with an existing " +
                "[McpTool]. Rename the meta-tool via McpToolSearchOptions.ToolName.");

        McpCallToolTool? callTool = null;
        if (options.EnableCallTool)
        {
            callTool = new McpCallToolTool(options);
            if (catalogNames.Contains(options.CallToolName) ||
                string.Equals(options.CallToolName, options.ToolName, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"McpIt: the call meta-tool name '{options.CallToolName}' collides with another " +
                    "tool. Rename it via McpToolSearchOptions.CallToolName.");
        }

        HashSet<string>? hidden = null;
        if (options.Mode is ToolSearchMode.SearchOnly or ToolSearchMode.Dynamic)
        {
            hidden = new HashSet<string>(catalogNames, StringComparer.Ordinal);
            foreach (var name in options.AlwaysListed)
            {
                if (name is null || !catalogNames.Contains(name))
                    throw new InvalidOperationException(
                        $"McpIt: McpToolSearchOptions.AlwaysListed names '{name}', which is not a tool in the " +
                        "catalog passed to WithToolSearch. Tools outside the catalog are always listed.");
                hidden.Remove(name);
            }

            // [McpTool(AlwaysListed = true)] (#28), carried into the catalog by the generator.
            foreach (var t in tools)
            {
                if (t is { AlwaysListed: true })
                    hidden.Remove(t.Name);
            }
        }

        McpToolSearchSessions? sessions = null;
        if (options.Mode == ToolSearchMode.Dynamic)
        {
            if (options.MaxDiscoveredTools < 1 || options.MaxDiscoveredTools > McpToolSearchOptions.MaxDiscoveredToolsCap)
                throw new ArgumentOutOfRangeException(
                    nameof(configure),
                    options.MaxDiscoveredTools,
                    $"McpToolSearchOptions.MaxDiscoveredTools must be between 1 and {McpToolSearchOptions.MaxDiscoveredToolsCap}.");
            sessions = new McpToolSearchSessions(hidden!, options.MaxDiscoveredTools);
            AddDynamicSessionSupport(builder.Services, sessions);
        }

        var tool = new McpToolSearchTool(new McpToolIndex(tools), options, sessions);

        // Register the prebuilt instances directly: the MCP server collects every McpServerTool
        // singleton from DI. This avoids WithTools<T>() / type scanning (reflection) entirely.
        builder.Services.AddSingleton<McpServerTool>(tool);

        if (callTool is not null)
        {
            builder.Services.AddSingleton<McpServerTool>(callTool);
            var callFilter = McpCallToolTool.Filter(options.CallToolName, options.ToolName);

            // PostConfigure + Insert(0): the rewrite runs before every other call-tool filter,
            // whatever order the app registered them in, so they all see the real tool.
            builder.Services.PostConfigure<McpServerOptions>(
                o => o.Filters.Request.CallToolFilters.Insert(0, callFilter));
        }

        if (hidden is not null)
        {
            var listFilter = HideFromList(hidden, sessions);
            builder.Services.PostConfigure<McpServerOptions>(
                o => o.Filters.Request.ListToolsFilters.Insert(0, listFilter));
        }

        return builder;
    }

    internal const string StatelessDynamicMessage =
        "McpIt: ToolSearchMode.Dynamic needs stateful MCP sessions, but the HTTP transport is stateless " +
        "(HttpServerTransportOptions.Stateless, true by default since MCP C# SDK 2.0): a stateless server " +
        "cannot keep a per-session tool list or send notifications/tools/list_changed. Use " +
        "ToolSearchMode.SearchOnly, or set WithHttpTransport(o => o.Stateless = false).";

    // Dynamic mode (#29): server wiring around the per-session tool sets.
    private static void AddDynamicSessionSupport(IServiceCollection services, McpToolSearchSessions sessions)
    {
        // Advertise tools.listChanged. The SDK already does so whenever tools are registered
        // (search_tools always is); set it explicitly so the capability does not depend on that.
        services.PostConfigure<McpServerOptions>(o =>
        {
            o.Capabilities ??= new ServerCapabilities();
            o.Capabilities.Tools ??= new ToolsCapability();
            o.Capabilities.Tools.ListChanged = true;
        });

        // Stateless Streamable HTTP has no session to hold the list and no channel for the
        // notification: fail when the transport options are first read (MapMcp, at startup) and
        // on host start, instead of silently sharing one list between every client.
        services.AddOptions<HttpServerTransportOptions>()
            .Validate(o => !o.Stateless, StatelessDynamicMessage)
            .ValidateOnStart();

        // Track exactly the live sessions: register when the SDK starts a session's run loop and
        // forget it when the loop ends (session deleted, idle timeout, shutdown). Searches never
        // create entries, so nothing outlives its session. PostConfigure wraps whatever handler
        // the app set, or the SDK default (McpServer.RunAsync). RunSessionHandler is experimental
        // in SDK 1.4.0 (MCPEXP002).
        services.PostConfigure<HttpServerTransportOptions>(o =>
        {
#pragma warning disable MCPEXP002
            var inner = o.RunSessionHandler;
            o.RunSessionHandler = async (context, server, cancellationToken) =>
            {
                // False when the table is full (or the id is already tracked): this session then
                // gets the search-only list, and must not remove an entry it does not own.
                var tracked = sessions.Begin(server.SessionId);
                try
                {
                    if (inner is not null)
                        await inner(context, server, cancellationToken).ConfigureAwait(false);
                    else
                        await server.RunAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    if (tracked)
                        sessions.End(server.SessionId);
                }
            };
#pragma warning restore MCPEXP002
        });
    }

    // tools/list filter for the search-only modes: drops the hidden catalog tools from the result
    // the rest of the pipeline built (the SDK's ToolCollection plus any ListToolsHandler), except,
    // in dynamic mode, the ones this session found. Hidden tools stay in the ToolCollection, so
    // tools/call still finds them by name. The filter only removes entries: it can never list a
    // tool the server does not have.
    private static McpRequestFilter<ListToolsRequestParams, ListToolsResult> HideFromList(
        HashSet<string> hidden, McpToolSearchSessions? sessions) =>
        next => async (request, cancellationToken) =>
        {
            var result = await next(request, cancellationToken).ConfigureAwait(false);
            var found = sessions?.Snapshot(request.Server?.SessionId);
            var list = result.Tools;
            for (var i = list.Count - 1; i >= 0; i--)
            {
                var name = list[i].Name;
                if (hidden.Contains(name) && found?.Contains(name) != true)
                    list.RemoveAt(i);
            }
            return result;
        };
}
