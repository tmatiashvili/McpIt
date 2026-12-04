using McpIt.Generator.Internal;

namespace McpIt.Generator;

public enum ParameterSource { Route, Query, Body }

public sealed record ParameterModel(
    string Name,
    string TypeFullyQualified,
    ParameterSource Source,
    string? Description = null,
    // Compact constraint spec derived from DataAnnotation attributes on the original
    // controller-action parameter. Format: pipe-separated entries in stable order
    // (req | range:MIN:MAX | strlen:MIN:MAX | minlen:N | maxlen:N | regex:PATTERN)
    // where regex is always last (patterns can contain '|').
    // Null when no supported DataAnnotation attributes are present.
    string? Constraints = null,
    // C# expression for the generated parameter's default value (e.g. "null", "1", "\"\"");
    // non-null when MVC treats the parameter as optional (issue #16), so the MCP SDK leaves it
    // out of "required" and accepts a call without it. Null for a required parameter.
    string? DefaultValue = null,
    // Query-string key when it differs from Name ([FromQuery(Name = "...")]), already URL-escaped.
    string? WireName = null,
    // Non-empty for a complex [FromQuery] or [AsParameters] argument: the members sent as
    // query-string pairs (or route values) instead of a JSON body (issue #15).
    EquatableArray<QueryMember> Members = default,
    // True for a flattened argument, even one with no bindable members (it then sends nothing).
    bool IsFlattened = false)
{
    public bool IsOptional => DefaultValue is not null;
}

/// <summary>
/// One member of a flattened [FromQuery] / [AsParameters] argument. <paramref name="Key"/> is the
/// URL-escaped query key (or route token name when <paramref name="IsRoute"/>);
/// <paramref name="Access"/> is the C# member-access chain appended to the argument name
/// (e.g. "?.Address?.City").
/// </summary>
public sealed record QueryMember(string Key, string Access, bool IsRoute = false);

public sealed record EndpointModel(
    string Namespace,
    string GeneratedClassName,
    string ToolName,
    string? Description,
    string HttpMethod,
    string RouteTemplate,
    EquatableArray<ParameterModel> Parameters,
    bool ReadOnly,
    bool Destructive,
    bool Idempotent,
    bool AllowDestructive,
    int? OutputMaxLength,
    EquatableArray<string> OutputFields,
    int? OutputMaxItems,
    string? Title,
    LocationInfo? Location,
    string? RequiredScope = null,
    // Discoverability metadata from [McpTool(Category/Keywords/Priority)]; feeds the generated
    // McpItToolCatalog only and never changes the emitted tool itself.
    string? Category = null,
    EquatableArray<string> Keywords = default,
    int Priority = 0,
    // Names of tool input parameters with neither an XML <param> nor a [Description];
    // drives the MCPGEN005 discoverability lint.
    EquatableArray<string> UndescribedParameters = default,
    // Set when the derived name/title dropped a trailing "Async" (issue #8): the name/title the
    // tool falls back to if the stripped name collides with another tool's name. Null otherwise.
    string? UnstrippedToolName = null,
    string? UnstrippedTitle = null,
    // Name of the existing request-body parameter when [McpToolBody] was ignored because the
    // action already has one; drives the MCPGEN006 warning. Null otherwise.
    string? ToolBodyConflict = null,
    // The endpoint's success type, listed as the tool's outputSchema with the JSON answer returned
    // as structuredContent (issue #22). Null when the type is unknown or not an object/collection,
    // when [McpToolOutput] shaping is on, or with [McpTool(StructuredOutput = false)].
    OutputSchemaInfo? OutputSchema = null)
{
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    // Reverts an Async-stripped name (and derived title) to the suffixed form after a collision.
    public EndpointModel WithAsyncSuffixKept() => UnstrippedToolName is null
        ? this
        : this with
        {
            ToolName = UnstrippedToolName,
            Title = UnstrippedTitle ?? Title,
            UnstrippedToolName = null,
            UnstrippedTitle = null
        };

    public bool HasBody
    {
        get
        {
            foreach (var p in Parameters)
                if (p.Source == ParameterSource.Body) return true;
            return false;
        }
    }

    public bool HasOutputShaping => OutputMaxLength.HasValue || OutputFields.Count > 0 || OutputMaxItems.HasValue;
}
