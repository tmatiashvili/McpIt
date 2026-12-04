using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using McpIt.Generator.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace McpIt.Generator;

/// <summary>
/// Incremental source generator that emits McpIt.Generated.McpItManifest at build time.
/// The class exposes a SHA-256 aggregate hash over all [McpTool]-annotated methods so CI
/// pipelines or MCP clients can verify tool-surface integrity against an approved snapshot.
///
/// Roslyn auto-discovers all IIncrementalGenerator implementations in the analyzer assembly;
/// this generator coexists with McpToolGenerator with no registration changes required.
///
/// P3 fingerprint coverage (controller-action scenario):
///   1. Tool name: explicit [McpTool(Name=...)] used verbatim; otherwise camelCase(method), minus a
///      trailing "Async" on Task/ValueTask returns unless that collides with another tool's name,
///      prefixed by class-level [McpTool(NamePrefix=...)] when present; suffix _vMAJOR[_MINOR]
///      appended when BOTH explicitName AND namePrefix are absent and an [ApiVersion] /
///      [MapToApiVersion] attribute can be resolved (mirrors ModelBuilder.Build naming exactly).
///   2. HTTP verb: read from [HttpGet]/[HttpPost]/[HttpPut]/[HttpPatch]/[HttpDelete] on the
///      method; empty string when no verb attribute is found.
///   3. Route: combined class-level [Route] + method-level verb route arg, following the same
///      RouteTokens.CombineControllerRoute logic as ModelBuilder (slash-trim and join with "/";
///      an action template starting with "~/" or "/" replaces the class prefix).
///
/// Remaining limitations:
///   Minimal-API handler methods: verb and route are determined by the surrounding MapGet(...)
///   call-syntax, which is NOT accessible via the attribute-driven pipeline; those handlers
///   are fingerprinted with empty verb/route strings.
///   API-version route-token substitution ({version:apiVersion} -> concrete segment) is NOT
///   applied to the manifest route; the raw template is stored.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class McpManifestGenerator : IIncrementalGenerator
{
    private const string McpToolAttributeFqn = "McpIt.McpToolAttribute";
    private const string DescriptionAttributeFqn = "System.ComponentModel.DescriptionAttribute";
    private const string CancellationTokenFqn = "System.Threading.CancellationToken";
    private const string RouteAttributeFqn = "Microsoft.AspNetCore.Mvc.RouteAttribute";

    // Mirrors ModelBuilder.VerbAttributes. Duplicated here because ModelBuilder is owned by the
    // main generator pipeline and must not be called from this generator directly. Unify in a
    // future refactor once both generators share a common model-building library.
    private static readonly (string Attr, string Verb)[] VerbAttributes =
    [
        ("Microsoft.AspNetCore.Mvc.HttpGetAttribute",    "GET"),
        ("Microsoft.AspNetCore.Mvc.HttpPostAttribute",   "POST"),
        ("Microsoft.AspNetCore.Mvc.HttpPutAttribute",    "PUT"),
        ("Microsoft.AspNetCore.Mvc.HttpDeleteAttribute", "DELETE"),
        ("Microsoft.AspNetCore.Mvc.HttpPatchAttribute",  "PATCH"),
    ];

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Discover every method that carries [McpTool] (controller actions AND minimal-API handlers).
        var toolEntries = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                fullyQualifiedMetadataName: McpToolAttributeFqn,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => ExtractManifestEntry(ctx))
            .Where(static e => e is not null)
            .Select(static (e, _) => e!)
            .Collect();

        // Emit one McpItManifest.g.cs file covering all discovered tools.
        context.RegisterSourceOutput(toolEntries, static (spc, entries) =>
        {
            // Do not emit a manifest for a tool-less assembly. Baking an empty McpItManifest
            // into every assembly with no [McpTool] methods (including McpIt.dll itself) would
            // collide with the consumer's own generated McpItManifest (CS0436).
            if (entries.IsDefaultOrEmpty) return;

            // Keep the Async suffix where stripping it would collide with another tool's name,
            // mirroring McpToolGenerator so the manifest names match the emitted tools (issue #8).
            var table = entries.Select(static e => new ToolNameEntry(e.ToolName, e.UnstrippedToolName)).ToArray();
            var resolved = entries
                .Select(e => AsyncSuffix.KeepsSuffix(e.ToolName, e.UnstrippedToolName, table)
                    ? e with { ToolName = e.UnstrippedToolName!, UnstrippedToolName = null }
                    : e)
                .ToImmutableArray();
            spc.AddSource("McpItManifest.g.cs", ManifestEmitter.Emit(resolved));
        });
    }

    // ---------------------------------------------------------------------------
    // Extraction: build a ManifestEntry from a [McpTool]-annotated method symbol.
    // ---------------------------------------------------------------------------

    private static ManifestEntry? ExtractManifestEntry(GeneratorAttributeSyntaxContext ctx)
    {
        if (ctx.TargetSymbol is not IMethodSymbol method) return null;

        var mcpAttr = ctx.Attributes.FirstOrDefault();

        // -----------------------------------------------------------------------
        // Tool-name derivation: mirrors ModelBuilder.Build naming exactly.
        // The logic is duplicated here because ModelBuilder is part of the main
        // generator pipeline and should not be called from this manifest pipeline.
        // TODO: unify in a future refactor (extract shared naming helper).
        // -----------------------------------------------------------------------
        var explicitName = mcpAttr?.NamedArguments
            .FirstOrDefault(static kv => kv.Key == "Name").Value.Value as string;

        var classMcpAttr = GetClassMcpAttribute(method.ContainingType);
        var namePrefix = classMcpAttr?.NamedArguments
            .FirstOrDefault(static kv => kv.Key == "NamePrefix").Value.Value as string;

        var apiVersion = ResolveApiVersion(method);

        // A derived name drops a trailing "Async" on Task/ValueTask-returning methods (issue #8);
        // the unstripped form is the fallback used when the stripped name collides.
        var strippedMethodName = AsyncSuffix.StrippedName(method);
        string DeriveName(string baseName)
        {
            var name = (string.IsNullOrWhiteSpace(namePrefix) ? string.Empty : namePrefix!) + ToCamelCase(baseName);
            // Only suffix a fully derived name; an explicit Name or NamePrefix means the author is
            // taking control of naming (and disambiguation) themselves (mirrors ModelBuilder.Build).
            if (string.IsNullOrWhiteSpace(namePrefix) && apiVersion is not null)
                name += "_v" + FormatVersionSegment(apiVersion).Replace('.', '_');
            return name;
        }
        var nameDerived = string.IsNullOrWhiteSpace(explicitName);
        var toolName = nameDerived ? DeriveName(strippedMethodName ?? method.Name) : explicitName!;
        var unstrippedToolName = nameDerived && strippedMethodName is not null ? DeriveName(method.Name) : null;

        var description = GetXmlSummary(method) ?? GetDescriptionAttribute(method) ?? string.Empty;

        // -----------------------------------------------------------------------
        // HTTP verb and route: read controller-action attributes.
        // Mirrors ModelBuilder.GetVerbAndRoute + GetClassRoute + CombineRoutes.
        // Minimal-API handler methods carry no verb/route attributes; they receive
        // empty strings (documented limitation above).
        // -----------------------------------------------------------------------
        var (httpVerb, methodRoute) = GetVerbAndRoute(method);
        var classRoute = RouteTokens.GetClassRoute(method.ContainingType);
        var route = RouteTokens.Expand(RouteTokens.CombineControllerRoute(classRoute, methodRoute), method);

        // Collect parameter surface, mirroring ModelBuilder's CancellationToken filter.
        var paramEntries = new List<ManifestParamEntry>();
        var hasBodyParameter = false;
        // Same endpoint kind as the tool (#32). A minimal-API handler's verb is not known here (it
        // is on the Map* call, which this pipeline does not see), so its arrays are classified by
        // the GET/DELETE rule (query values), as 1.8.0 did: hashes of existing GET/DELETE tools do
        // not change. Only [McpToolBody] next to an array on a POST/PUT/PATCH handler differs from
        // the tool, which ignores [McpToolBody] there (MCPGEN006).
        var isController = ParameterClassifier.DerivesFromControllerBase(method.ContainingType);
        var endpointKind = isController
            ? ParameterClassifier.ControllerKind(method.ContainingType)
            : EndpointKind.MinimalApi;
        var classifyVerb = isController ? httpVerb : "GET";
        foreach (var p in method.Parameters)
        {
            if (IsCancellationToken(p.Type)) continue;
            var classified = ParameterClassifier.Classify(p, route, endpointKind, classifyVerb);
            // DI / HTTP-context parameters stay in the fingerprint (unchanged hashes) but are
            // never a body: the tool leaves them out.
            // Their declared type is fingerprinted (#33: also a BindAsync type that has a TryParse).
            var outside = ParameterClassifier.IsBoundOutsideRequest(p, endpointKind, classifyVerb);
            paramEntries.Add(new ManifestParamEntry(p.Name, outside ? p.Type.ToDisplayString() : ManifestType(p, classified)));
            if (classified.Source is ParameterSource.Body or ParameterSource.Form && !outside)
                hasBodyParameter = true;
        }

        // [McpToolBody(typeof(T))] adds a body argument to the tool (mirrors ModelBuilder via
        // ToolBody), so it is part of the fingerprinted surface. It is ignored, as in the tool
        // itself, when the method already has a request-body parameter (MCPGEN006).
        if (!hasBodyParameter && ToolBody.Find(method) is { } bodyAttr && ToolBody.ReadType(bodyAttr) is { } bodyType)
        {
            var bodyName = ToolBody.ChooseName(paramEntries.Select(static e => e.Name));
            paramEntries.Add(new ManifestParamEntry(bodyName, bodyType.ToDisplayString()));
        }

        return new ManifestEntry(
            ToolName: toolName,
            Description: description,
            HttpVerb: httpVerb,
            Route: route,
            Parameters: new EquatableArray<ManifestParamEntry>(paramEntries),
            UnstrippedToolName: unstrippedToolName);
    }

    // The type fingerprinted for a parameter. File arguments (#23) are McpFileArgument /
    // McpFileArgument[] in the tool's schema, and a [FromForm] model is a generated mirror of the
    // model, so both differ from the declared type; other parameters keep the declared type name
    // (unchanged hashes for existing tools).
    // (#33) A value parsed from one string is a string (string[] for a collection) in tools/list, so
    // it is fingerprinted as one: a tool taking `OrderId id` hashes like one taking `string id`. A
    // [FromQuery]/[AsParameters] object mirrored because of such members is `query:<type>`.
    private static string ManifestType(IParameterSymbol p, ParameterModel classified)
    {
        if (ParameterClassifier.FileKind(p.Type) is { } kind)
            return ParameterClassifier.FileArgumentTypeFor(kind).Replace("global::", string.Empty);
        if (classified.FormModelClass is not null)
            return (classified.Source == ParameterSource.Query ? "query:" : "form:") + p.Type.ToDisplayString();
        if (classified.StringBound)
        {
            var nullable = p.NullableAnnotation == NullableAnnotation.Annotated ||
                p.Type is INamedTypeSymbol { IsGenericType: true } g && g.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T;
            var array = classified.TypeFullyQualified.StartsWith("global::System.String[]", System.StringComparison.Ordinal);
            return "string" + (array ? "[]" : string.Empty) + (nullable ? "?" : string.Empty);
        }
        return p.Type.ToDisplayString();
    }

    // ---------------------------------------------------------------------------
    // HTTP verb + route helpers (mirror ModelBuilder's controller-action logic;
    // duplicated here and should be unified in a future refactor).
    // ---------------------------------------------------------------------------

    private static (string Verb, string Route) GetVerbAndRoute(IMethodSymbol method)
    {
        foreach (var attr in method.GetAttributes())
        {
            var name = attr.AttributeClass?.ToDisplayString();
            var match = VerbAttributes.FirstOrDefault(v => v.Attr == name);
            if (match.Attr is not null)
            {
                var route = attr.ConstructorArguments.Length > 0
                    ? attr.ConstructorArguments[0].Value as string ?? string.Empty
                    : string.Empty;
                return (match.Verb, route);
            }
        }
        // No verb attribute found: empty strings indicate undetermined verb/route
        // (common for minimal-API handlers; documented limitation).
        return (string.Empty, string.Empty);
    }


    // ---------------------------------------------------------------------------
    // API-version helpers (mirror ModelBuilder's private methods; duplicated here
    // and should be unified in a future refactor).
    //
    // Priority: method [MapToApiVersion] > method [ApiVersion] > controller [ApiVersion].
    // Matched by simple type name so it works for both the modern Asp.Versioning package
    // and the legacy Microsoft.AspNetCore.Mvc.Versioning one.
    // ---------------------------------------------------------------------------

    private static string? ResolveApiVersion(IMethodSymbol method)
        => HighestVersion(method, "MapToApiVersionAttribute")
        ?? HighestVersion(method, "ApiVersionAttribute")
        ?? HighestVersion(method.ContainingType, "ApiVersionAttribute");

    private static string? HighestVersion(ISymbol symbol, string attrSimpleName)
    {
        string? best = null;
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.Name != attrSimpleName) continue;
            var v = ReadVersionFromAttribute(attr);
            if (v is null) continue;
            if (best is null || CompareVersions(v, best) > 0) best = v;
        }
        return best;
    }

    // Handles the common ApiVersion constructor shapes: ("1.0"), (1.0), (1, 0[, status]).
    private static string? ReadVersionFromAttribute(AttributeData attr)
    {
        var args = attr.ConstructorArguments;
        if (args.Length == 0 || args[0].IsNull) return null;
        switch (args[0].Value)
        {
            case string s:
                return string.IsNullOrWhiteSpace(s) ? null : s;
            case double d:
                return d.ToString("0.0###", CultureInfo.InvariantCulture);
            case int major when args.Length >= 2 && args[1].Value is int minor:
                return $"{major}.{minor}";
            case int major:
                return major.ToString(CultureInfo.InvariantCulture);
            default:
                return null;
        }
    }

    // URL-segment convention: major-only when minor is zero (v1 not v1.0);
    // non-zero minor is preserved (v2.1). Mirrors ModelBuilder.FormatVersionSegment.
    private static string FormatVersionSegment(string version)
    {
        var dot = version.IndexOf('.');
        if (dot < 0) return version;
        var minorPart = version.Substring(dot + 1);
        if (double.TryParse(minorPart, NumberStyles.Any, CultureInfo.InvariantCulture, out var minor) && minor == 0)
            return version.Substring(0, dot);
        return version;
    }

    private static int CompareVersions(string a, string b)
    {
        var (am, an) = ParseVersion(a);
        var (bm, bn) = ParseVersion(b);
        if (am != bm) return am.CompareTo(bm);
        if (an != bn) return an.CompareTo(bn);
        return string.CompareOrdinal(a, b);
    }

    private static (double Major, double Minor) ParseVersion(string v)
    {
        var dot = v.IndexOf('.');
        double major = 0, minor = 0;
        if (dot < 0)
            double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out major);
        else
        {
            double.TryParse(v.Substring(0, dot), NumberStyles.Any, CultureInfo.InvariantCulture, out major);
            double.TryParse(v.Substring(dot + 1), NumberStyles.Any, CultureInfo.InvariantCulture, out minor);
        }
        return (major, minor);
    }

    // ---------------------------------------------------------------------------
    // Attribute helpers.
    // ---------------------------------------------------------------------------

    private static AttributeData? GetClassMcpAttribute(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString() == McpToolAttributeFqn);

    // Filters out both CancellationToken and CancellationToken? to match ModelBuilder's behavior.
    private static bool IsCancellationToken(ITypeSymbol type)
    {
        // Unwrap Nullable<CancellationToken> (handles CancellationToken? in source).
        if (type is INamedTypeSymbol { IsGenericType: true } named &&
            named.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T)
            type = named.TypeArguments[0];

        return type.ToDisplayString() == CancellationTokenFqn;
    }

    private static string ToCamelCase(string s) =>
        string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s.Substring(1);

    private static string? GetXmlSummary(IMethodSymbol method)
    {
        var xml = method.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var summary = XDocument.Parse(xml).Descendants("summary").FirstOrDefault();
            var text = DocText.Render(summary);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch { return null; }
    }

    private static string? GetDescriptionAttribute(IMethodSymbol method)
    {
        var attr = method.GetAttributes().FirstOrDefault(static a =>
            a.AttributeClass?.ToDisplayString() == DescriptionAttributeFqn);
        return attr is { ConstructorArguments.Length: > 0 }
            ? attr.ConstructorArguments[0].Value as string
            : null;
    }
}
