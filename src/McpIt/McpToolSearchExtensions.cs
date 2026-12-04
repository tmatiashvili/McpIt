using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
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
    /// returning every tool; add the <c>call_tool</c> meta-tool.</param>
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
    /// </remarks>
    /// <exception cref="InvalidOperationException">A meta-tool name collides with a catalog tool,
    /// or <see cref="McpToolSearchOptions.AlwaysListed"/> names a tool that is not in the catalog.</exception>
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

        var tool = new McpToolSearchTool(new McpToolIndex(tools), options);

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
        if (options.Mode == ToolSearchMode.SearchOnly)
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
            var listFilter = HideFromList(hidden);
            builder.Services.PostConfigure<McpServerOptions>(
                o => o.Filters.Request.ListToolsFilters.Insert(0, listFilter));
        }

        return builder;
    }

    // tools/list filter for search-only mode: drops the hidden catalog tools from the result the
    // rest of the pipeline built (the SDK's ToolCollection plus any ListToolsHandler). Hidden
    // tools stay in the ToolCollection, so tools/call still finds them by name.
    private static McpRequestFilter<ListToolsRequestParams, ListToolsResult> HideFromList(HashSet<string> hidden) =>
        next => async (request, cancellationToken) =>
        {
            var result = await next(request, cancellationToken).ConfigureAwait(false);
            var list = result.Tools;
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (hidden.Contains(list[i].Name))
                    list.RemoveAt(i);
            }
            return result;
        };
}
