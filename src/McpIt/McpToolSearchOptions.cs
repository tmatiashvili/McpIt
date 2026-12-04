using System.Collections.Generic;

namespace McpIt;

/// <summary>
/// Options for the <c>search_tools</c> meta-tool registered by
/// <see cref="McpToolSearchExtensions.WithToolSearch"/>.
/// </summary>
public sealed class McpToolSearchOptions
{
    /// <summary>The hard upper bound for <see cref="MaxResults"/>.</summary>
    public const int MaxResultsCap = 25;

    /// <summary>The upper bound for <see cref="MaxDiscoveredTools"/>.</summary>
    public const int MaxDiscoveredToolsCap = 500;

    /// <summary>
    /// Name of the meta-tool in <c>tools/list</c>. Defaults to <c>search_tools</c>. Must not
    /// collide with one of your own tool names.
    /// </summary>
    public string ToolName { get; set; } = "search_tools";

    /// <summary>
    /// Maximum number of results a single call returns, and the count returned when the caller
    /// omits <c>limit</c>. Defaults to 5; must be between 1 and <see cref="MaxResultsCap"/>.
    /// Small values keep each search response cheap in tokens.
    /// </summary>
    public int MaxResults { get; set; } = 5;

    /// <summary>
    /// Replaces the built-in tool description shown to the model. Leave null to use the default,
    /// which tells the model to call this tool first whenever it is unsure which tool fits.
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Whether <c>tools/list</c> keeps every tool (<see cref="ToolSearchMode.ListAll"/>, the
    /// default) or lists only the meta-tools and pinned tools
    /// (<see cref="ToolSearchMode.SearchOnly"/>), optionally growing per session with the tools
    /// that session found (<see cref="ToolSearchMode.Dynamic"/>, 1.8.0+). In both search modes
    /// each search result also carries the tool's full <c>inputSchema</c>, so the agent can call
    /// it without seeing it in <c>tools/list</c>.
    /// </summary>
    public ToolSearchMode Mode { get; set; } = ToolSearchMode.ListAll;

    /// <summary>
    /// Names of catalog tools that <c>tools/list</c> keeps in
    /// <see cref="ToolSearchMode.SearchOnly"/> and <see cref="ToolSearchMode.Dynamic"/> mode, for the few tools an agent needs on every
    /// task. Each name must be a tool in the catalog passed to
    /// <see cref="McpToolSearchExtensions.WithToolSearch"/>. Ignored in
    /// <see cref="ToolSearchMode.ListAll"/> mode. Tools that are not in the catalog (registered
    /// by hand, for example) are always listed and need no entry here. Catalog tools marked
    /// <c>[McpTool(AlwaysListed = true)]</c> (1.8.0+) are pinned as well, without an entry here.
    /// </summary>
    public ICollection<string> AlwaysListed { get; } = new List<string>();

    /// <summary>
    /// In <see cref="ToolSearchMode.Dynamic"/> mode, how many found tools each session's
    /// <c>tools/list</c> keeps on top of the pinned ones (1.8.0+). When a search adds a tool to a
    /// full set, the least recently found tool leaves the list. Defaults to 20; must be between 1
    /// and <see cref="MaxDiscoveredToolsCap"/>. Ignored in the other modes.
    /// </summary>
    public int MaxDiscoveredTools { get; set; } = 20;

    /// <summary>
    /// Adds a <c>call_tool(name, arguments)</c> meta-tool, for MCP clients that only call tools
    /// they saw in <c>tools/list</c>. The call is dispatched to the named tool inside the MCP
    /// server's own <c>tools/call</c> pipeline, so request filters, scope gates and tracing apply
    /// exactly as for a direct call. Defaults to false.
    /// </summary>
    public bool EnableCallTool { get; set; }

    /// <summary>
    /// Name of the <c>call_tool</c> meta-tool when <see cref="EnableCallTool"/> is true.
    /// Defaults to <c>call_tool</c>. Must not collide with <see cref="ToolName"/> or a catalog
    /// tool.
    /// </summary>
    public string CallToolName { get; set; } = "call_tool";
}

/// <summary>How <c>tools/list</c> behaves once <c>search_tools</c> is registered.</summary>
public enum ToolSearchMode
{
    /// <summary>
    /// <c>tools/list</c> returns every tool plus <c>search_tools</c>. The default, and the
    /// behavior before this option existed.
    /// </summary>
    ListAll = 0,

    /// <summary>
    /// <c>tools/list</c> returns <c>search_tools</c>, <c>call_tool</c> (when enabled), the
    /// catalog tools named in <see cref="McpToolSearchOptions.AlwaysListed"/> or marked
    /// <c>[McpTool(AlwaysListed = true)]</c> (<see cref="McpToolDescriptor.AlwaysListed"/>), and any tool that
    /// is not in the catalog. The other catalog tools are found through <c>search_tools</c>,
    /// whose results then include each tool's <c>inputSchema</c>; <c>tools/call</c> still
    /// accepts every tool by name. For large APIs, where the full list costs tens of thousands
    /// of tokens before the first call.
    /// </summary>
    SearchOnly = 1,

    /// <summary>
    /// Like <see cref="SearchOnly"/>, and each <c>search_tools</c> call also adds the tools it
    /// found to the calling session's <c>tools/list</c> and sends that session
    /// <c>notifications/tools/list_changed</c>, so clients that only call listed tools see the
    /// found tool with its own schema and annotations (1.8.0+). Each session keeps at most
    /// <see cref="McpToolSearchOptions.MaxDiscoveredTools"/> found tools, evicting the least
    /// recently found; other sessions are not affected. Needs stateful sessions: with the
    /// Streamable HTTP transport in stateless mode (<c>HttpServerTransportOptions.Stateless</c>)
    /// the server fails at startup. Transports without a session id, such as stdio, are treated
    /// as one session.
    /// </summary>
    Dynamic = 2,
}
