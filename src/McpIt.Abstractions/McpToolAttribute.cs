using System;

namespace McpIt;

/// <summary>
/// Marks an ASP.NET Core controller action to be exposed as an MCP tool.
/// Opt-in: only annotated actions are turned into tools.
/// <para>
/// When placed on a controller <b>class</b>, the attribute sets defaults that are
/// inherited by the action-level <c>[McpTool]</c> attributes in that class. It does
/// not expose anything by itself: an action is still only turned into a tool if the
/// action itself carries <c>[McpTool]</c>.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class McpToolAttribute : Attribute
{
    /// <summary>
    /// Optional explicit tool name. When null, the name is derived from the method name.
    /// <para>
    /// On a controller <b>class</b> this property has no meaning and is ignored; use
    /// <see cref="NamePrefix"/> to influence the names of the class's action tools.
    /// </para>
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Acknowledges that this tool performs a destructive (state-changing) operation.
    /// Set to <c>true</c> to suppress the MCPGEN002 destructive-operation warning.
    /// <para>
    /// On a controller <b>class</b> this acts as a default: an action is treated as
    /// destructive-acknowledged if either the action or the containing class sets
    /// <c>AllowDestructive = true</c>.
    /// </para>
    /// <para>
    /// A loopback call that times out (<c>McpEndpointsOptions.Timeout</c>, 100 s by default) or is
    /// cancelled does not stop the endpoint: the write can still commit after the agent was told the
    /// call failed, and a retry by the agent or a resilience handler repeats it. Give slow write
    /// endpoints a longer timeout and make them idempotent where possible.
    /// </para>
    /// </summary>
    public bool AllowDestructive { get; set; }

    /// <summary>
    /// Optional human-friendly display title for the tool. When null, a title is derived
    /// automatically from the method name by splitting on PascalCase word boundaries
    /// (for example, "GetOrderById" becomes "Get Order By Id").
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Only applies when the attribute is placed on a controller <b>class</b>.
    /// Prepended to the derived (camelCase method-name) tool name of each
    /// <c>[McpTool]</c>-annotated action in that class. It is not applied when an
    /// action specifies an explicit <see cref="Name"/> (the explicit name wins
    /// verbatim). When placed on a method, this property is ignored.
    /// </summary>
    public string? NamePrefix { get; set; }

    /// <summary>
    /// When set, the generated tool verifies the caller's <see cref="System.Security.Claims.ClaimsPrincipal"/>
    /// carries this OAuth scope before the loopback call, returning a structured JSON error otherwise.
    /// Scope matching checks a space-delimited <c>scope</c> claim (OAuth convention) and
    /// individual <c>scp</c> or <c>scope</c> claims. Works for both controller and minimal-API tools.
    /// </summary>
    public string? RequiredScope { get; set; }

    /// <summary>
    /// Optional category used to group related tools for discovery and ranking
    /// (for example "orders" or "billing"). On a controller <b>class</b> this acts as a
    /// default for every action tool in that class; an action-level value wins.
    /// </summary>
    public string? Category { get; set; }

    /// <summary>
    /// Optional search keywords and synonyms that help an AI agent find this tool when its
    /// wording differs from the tool's name and description (for example
    /// <c>new[] { "purchase", "checkout" }</c> on a <c>createOrder</c> tool). Used by the
    /// generated tool catalog, <c>search_tools</c> ranking and discovery documents.
    /// </summary>
    public string[]? Keywords { get; set; }

    /// <summary>
    /// Optional ranking boost. Higher values rank the tool earlier when several tools match a
    /// query equally well. Defaults to <c>0</c>; negative values demote a tool.
    /// </summary>
    public int Priority { get; set; }

    /// <summary>
    /// Whether the tool lists an <c>outputSchema</c> built from the action's typed result and returns
    /// a successful JSON answer as <c>structuredContent</c> next to the text block. Defaults to
    /// <c>true</c>; it only has an effect when the result type is known: <c>T</c>,
    /// <c>Task&lt;T&gt;</c>, <c>ActionResult&lt;T&gt;</c>, <c>Ok&lt;T&gt;</c> / <c>Results&lt;Ok&lt;T&gt;, ...&gt;</c>, or
    /// <c>[ProducesResponseType(typeof(T), 2xx)]</c> on an <c>IActionResult</c> / <c>IResult</c> action,
    /// where <c>T</c> is an object or a collection (a collection is listed as <c>{"result": [...]}</c>).
    /// <c>[McpToolOutput]</c> shaping turns it off. Set <c>false</c> for endpoints whose answers vary
    /// in shape.
    /// <para>
    /// On a controller <b>class</b> this acts as a default for its actions; an action that sets it
    /// explicitly wins.
    /// </para>
    /// </summary>
    public bool StructuredOutput { get; set; } = true;

    /// <summary>
    /// Time limit, in seconds, for this tool's loopback call (1.8.0+). <c>0</c> (the default) uses
    /// <c>McpEndpointsOptions.Timeout</c> alone; a negative value is ignored like <c>0</c>. When the limit
    /// elapses the call is abandoned and the agent gets an error naming the limit; the endpoint may still
    /// complete the call.
    /// <para>
    /// <c>McpEndpointsOptions.Timeout</c> (the loopback <c>HttpClient</c> timeout, 100 s by default) stays
    /// the upper bound: a larger value here only takes effect when that option is at least as large, or
    /// <c>Timeout.InfiniteTimeSpan</c>.
    /// </para>
    /// <para>
    /// On a controller <b>class</b> this acts as a default for its actions; an action that sets a
    /// positive value wins.
    /// </para>
    /// </summary>
    public int TimeoutSeconds { get; set; }

    /// <summary>
    /// Keeps the tool in <c>tools/list</c> when <c>WithToolSearch</c> runs in search-only or
    /// dynamic mode, for the few tools an agent needs on every task (1.8.0+). Same effect as
    /// adding the tool's name to <c>McpToolSearchOptions.AlwaysListed</c>, but declared on the
    /// endpoint, so it follows renames. No effect in the default list-all mode; not part of the
    /// manifest hash.
    /// <para>
    /// On a controller <b>class</b> this acts as a default for its actions; an action that sets it
    /// explicitly wins.
    /// </para>
    /// </summary>
    public bool AlwaysListed { get; set; }
}
