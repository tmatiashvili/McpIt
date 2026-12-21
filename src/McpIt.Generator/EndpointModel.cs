using McpIt.Generator.Internal;

namespace McpIt.Generator;

// Form: sent as a multipart/form-data part (IFormFile, IFormFileCollection, [FromForm]; #23).
public enum ParameterSource { Route, Query, Body, Form }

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
    // Binding alias when different from Name. Query keys are URL-escaped, route token names are raw.
    string? WireName = null,
    // Non-empty for a complex [FromQuery] or [AsParameters] argument: the members sent as
    // query-string pairs (or route values) instead of a JSON body (issue #15).
    EquatableArray<QueryMember> Members = default,
    // True for a flattened argument, even one with no bindable members (it then sends nothing).
    bool IsFlattened = false,
    // Form arguments (#23): the multipart parts this argument sends (form fields and files).
    EquatableArray<FormPart> FormParts = default,
    // Set for a [FromForm] model: the name of the generated argument class that mirrors the model
    // (files as McpFileArgument), and that class's properties. TypeFullyQualified names it.
    string? FormModelClass = null,
    EquatableArray<FormModelProperty> FormModelProperties = default,
    // (#30) Further generated classes the model's mirror refers to: nested objects and collection
    // items that hold files, mirrored with McpFileArgument members.
    EquatableArray<FormMirrorClass> FormNestedClasses = default,
    // (#32) True when the parameter is the JSON body only because the endpoint infers it (no
    // [FromBody]); on a GET/DELETE tool that drives the MCPGEN008 hint.
    bool InferredBody = false,
    // (#33) True when the tool argument is a string because the endpoint parses the value from one
    // string (TryParse, IParsable<T>, TypeConverter, a custom model binder); the declared type differs.
    bool StringBound = false)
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

// Items (#30): a collection of objects, sent with indexed names (Items[0].Name) through ItemParts.
public enum FormPartKind { Field, File, Files, Items }

/// <summary>
/// One multipart part of a form argument (#23). <paramref name="Key"/> is the part name model
/// binding reads (not escaped); <paramref name="Access"/> is the C# member-access chain appended to
/// the argument name ("" for the argument itself, "?.Address?.City" for a model member). For
/// <see cref="FormPartKind.Items"/>, <paramref name="ItemParts"/> are the parts of one item: their
/// Key is appended to the indexed name ("Items[0]" + ".Name") and their Access to the item.
/// </summary>
public sealed record FormPart(FormPartKind Kind, string Key, string Access,
    EquatableArray<FormPart> ItemParts = default);

/// <summary>A generated class mirroring a nested [FromForm] object or collection item that holds files (#30) or values parsed from one string (#33), or a nested query object (#33).</summary>
public sealed record FormMirrorClass(string Name, EquatableArray<FormModelProperty> Properties);

/// <summary>
/// A property of the generated class that mirrors a [FromForm] model in the tool's input schema:
/// the model's ordinary members keep their type (made nullable unless required), file members
/// become McpFileArgument / McpFileArgument[].
/// </summary>
public sealed record FormModelProperty(
    string Name, string TypeFullyQualified, string? Description, string? Constraints, bool Required);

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
    OutputSchemaInfo? OutputSchema = null,
    // [McpTool(TimeoutSeconds)] (#27): the per-tool loopback time limit, passed to the invoker as
    // McpToolOutputShape.Timeout. Null when unset, zero or negative (McpEndpointsOptions.Timeout applies).
    int? TimeoutSeconds = null,
    // [McpTool(AlwaysListed = true)] (#28): pinned in tools/list by WithToolSearch's search-only
    // modes. Feeds the generated McpItToolCatalog only; not part of the manifest hash.
    bool AlwaysListed = false,
    // (#32) How the endpoint binds unattributed parameters; drives the MCPGEN007/MCPGEN008 text.
    EndpointKind Kind = EndpointKind.ApiController,
    // (#33) False when the endpoint cannot read a body that [McpToolBody] would send: a minimal-API
    // handler without HttpContext/HttpRequest/Stream/PipeReader/IHttpContextAccessor, or any
    // endpoint that reads an IFormCollection. Silences MCPGEN007.
    bool CanUseToolBody = true,
    // [McpTool(OpenWorld)] (#36): the openWorldHint; false unless set on the action or class.
    bool OpenWorld = false,
    // (#36) Set when one [McpTool] combines ReadOnly = true with AllowDestructive = true or
    // Destructive = true; the MCPGEN009 detail text. Null otherwise.
    string? SafetyConflict = null,
    bool AmbiguousRoute = false)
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
                if (p.Source is ParameterSource.Body or ParameterSource.Form) return true;
            return false;
        }
    }

    // The parameter sent as the JSON body: an explicit [FromBody] one before an inferred one, so an
    // inferred parameter can never displace it.
    public ParameterModel? BodyParameter
    {
        get
        {
            ParameterModel? inferred = null;
            foreach (var p in Parameters)
            {
                if (p.Source != ParameterSource.Body) continue;
                if (!p.InferredBody) return p;
                inferred ??= p;
            }
            return inferred;
        }
    }

    public bool HasOutputShaping => OutputMaxLength.HasValue || OutputFields.Count > 0 || OutputMaxItems.HasValue;
}
