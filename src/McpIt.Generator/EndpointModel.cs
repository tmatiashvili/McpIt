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
    string? DefaultValue = null)
{
    public bool IsOptional => DefaultValue is not null;
}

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
    string? ToolBodyConflict = null)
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
