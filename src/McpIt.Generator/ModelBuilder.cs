using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using McpIt.Generator.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace McpIt.Generator;

public static class ModelBuilder
{
    private static readonly (string Attr, string Verb)[] VerbAttributes =
    [
        ("Microsoft.AspNetCore.Mvc.HttpGetAttribute", "GET"),
        ("Microsoft.AspNetCore.Mvc.HttpPostAttribute", "POST"),
        ("Microsoft.AspNetCore.Mvc.HttpPutAttribute", "PUT"),
        ("Microsoft.AspNetCore.Mvc.HttpDeleteAttribute", "DELETE"),
        ("Microsoft.AspNetCore.Mvc.HttpPatchAttribute", "PATCH")
    ];

    public static EndpointModel? Build(GeneratorAttributeSyntaxContext ctx)
    {
        if (ctx.TargetSymbol is not IMethodSymbol method) return null;

        // Controller pipeline: skip non-controller classes.
        // Minimal-API handler methods live in plain classes and are processed
        // by the separate Map*-invocation pipeline in McpToolGenerator.
        if (!InheritsFromControllerBase(method.ContainingType)) return null;

        var ns = method.ContainingType.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : method.ContainingType.ContainingNamespace.ToDisplayString();

        var className = $"{method.ContainingType.Name}_{method.Name}_Tool";

        var mcpAttr = ctx.Attributes.FirstOrDefault();
        var classMcpAttr = GetClassMcpAttribute(method.ContainingType);

        var explicitName = mcpAttr?.NamedArguments
            .FirstOrDefault(kv => kv.Key == "Name").Value.Value as string;
        // Class-level NamePrefix only applies to the DERIVED name; an explicit
        // action Name fully overrides and is used verbatim with no prefix.
        var namePrefix = classMcpAttr?.NamedArguments
            .FirstOrDefault(kv => kv.Key == "NamePrefix").Value.Value as string;
        // Resolved here because a derived tool name folds in the API version to keep versioned
        // variants distinct: the same action in separate per-version controllers would otherwise
        // derive the same name and collide at the MCP layer.
        var apiVersion = ResolveApiVersion(method);
        // A derived name drops a trailing "Async" on Task/ValueTask-returning methods (issue #8);
        // the unstripped form is kept on the model as the fallback for a name collision.
        var strippedMethodName = AsyncSuffix.StrippedName(method);
        string DeriveName(string baseName)
        {
            var name = (string.IsNullOrWhiteSpace(namePrefix) ? string.Empty : namePrefix!) + ToCamelCase(baseName);
            // Only suffix a fully derived name; an explicit Name or NamePrefix means the author is
            // taking control of naming (and disambiguation) themselves.
            if (string.IsNullOrWhiteSpace(namePrefix) && apiVersion is not null)
                name += "_v" + FormatVersionSegment(apiVersion).Replace('.', '_');
            return name;
        }
        var nameDerived = string.IsNullOrWhiteSpace(explicitName);
        var toolName = nameDerived ? DeriveName(strippedMethodName ?? method.Name) : explicitName!;
        var unstrippedToolName = nameDerived && strippedMethodName is not null ? DeriveName(method.Name) : null;

        var actionAllowDestructive = mcpAttr?.NamedArguments
            .FirstOrDefault(kv => kv.Key == "AllowDestructive").Value.Value is bool b && b;
        var classAllowDestructive = classMcpAttr?.NamedArguments
            .FirstOrDefault(kv => kv.Key == "AllowDestructive").Value.Value is bool cb && cb;
        var allowDestructive = actionAllowDestructive || classAllowDestructive;

        var (httpMethod, methodRoute) = GetVerbAndRoute(method);
        var classRoute = RouteTokens.GetClassRoute(method.ContainingType);
        var route = RouteTokens.CombineControllerRoute(classRoute, methodRoute);

        // Expand MVC route tokens ([controller], [action], [area]) so the loopback path matches
        // the URL MVC actually registers; otherwise the call 404s on the literal "[controller]".
        route = RouteTokens.Expand(route, method);

        // Resolve URL-segment API versioning so {version:apiVersion} becomes a concrete
        // segment per endpoint, otherwise the loopback call 404s on the literal token.
        route = SubstituteApiVersionToken(route, apiVersion);

        var description = GetXmlSummary(method) ?? GetDescriptionAttribute(method);

        var classSafety = SafetyHints.Read(classMcpAttr);
        var actionSafety = SafetyHints.Read(mcpAttr);
        var (readOnly, destructive, idempotent, openWorld) = SafetyHints.Resolve(httpMethod, classSafety, actionSafety);

        var (outputMaxLength, outputFields, outputMaxItems) = GetOutputShaping(method);

        var explicitTitle = mcpAttr?.NamedArguments
            .FirstOrDefault(kv => kv.Key == "Title").Value.Value as string;
        var titleDerived = string.IsNullOrWhiteSpace(explicitTitle);
        var title = titleDerived
            ? DeriveTitle(strippedMethodName ?? method.Name)
            : explicitTitle!;
        var unstrippedTitle = titleDerived && unstrippedToolName is not null ? DeriveTitle(method.Name) : null;

        var requiredScope = mcpAttr?.NamedArguments
            .FirstOrDefault(kv => kv.Key == "RequiredScope").Value.Value as string;

        var (category, keywords, priority) = GetDiscoverability(mcpAttr, classMcpAttr);

        var paramDescriptions = GetXmlParamDescriptions(method);

        var cancellationTokenType = ctx.SemanticModel.Compilation
            .GetTypeByMetadataName("System.Threading.CancellationToken");
        // [ApiController] or not decides where unattributed parameters go (#32). Parameters bound
        // from DI or the HTTP context are not tool arguments.
        var endpointKind = ParameterClassifier.ControllerKind(method.ContainingType);
        var requestParameters = method.Parameters
            .Where(p => !ParameterClassifier.IsBoundOutsideRequest(p, endpointKind)).ToArray();
        var undescribed = GetUndescribedParameters(requestParameters, paramDescriptions, cancellationTokenType);

        var parameters = requestParameters
            .Where(p => !IsCancellationToken(p.Type, cancellationTokenType))
            .Select(p =>
            {
                var model = ParameterClassifier.Classify(p, route, endpointKind, httpMethod);
                if (paramDescriptions.TryGetValue(p.Name, out var desc) && !string.IsNullOrWhiteSpace(desc))
                    model = model with { Description = desc };
                return model;
            })
            .ToArray();

        var (bodyParams, bodyUndescribed, bodyConflict) = ApplyToolBody(
            ToolBody.Find(method), parameters, undescribed);
        parameters = bodyParams;
        undescribed = bodyUndescribed;

        return new EndpointModel(
            Namespace: ns,
            GeneratedClassName: className,
            ToolName: toolName,
            Description: description,
            HttpMethod: httpMethod,
            RouteTemplate: route,
            Parameters: new EquatableArray<ParameterModel>(parameters),
            ReadOnly: readOnly,
            Destructive: destructive,
            Idempotent: idempotent,
            AllowDestructive: allowDestructive,
            OutputMaxLength: outputMaxLength,
            OutputFields: new EquatableArray<string>(outputFields),
            OutputMaxItems: outputMaxItems,
            Title: title,
            Location: LocationInfo.From(method.Locations.FirstOrDefault() ?? Location.None),
            RequiredScope: requiredScope,
            Category: category,
            Keywords: new EquatableArray<string>(keywords),
            Priority: priority,
            UndescribedParameters: new EquatableArray<string>(undescribed),
            UnstrippedToolName: unstrippedToolName,
            UnstrippedTitle: unstrippedTitle,
            ToolBodyConflict: bodyConflict,
            OutputSchema: ResolveOutputSchema(method, mcpAttr, classMcpAttr, outputMaxLength, outputFields, outputMaxItems),
            TimeoutSeconds: ResolveTimeoutSeconds(mcpAttr, classMcpAttr),
            AlwaysListed: ReadAlwaysListed(mcpAttr, classMcpAttr),
            Kind: endpointKind,
            CanUseToolBody: ParameterClassifier.CanUseToolBody(method.Parameters, endpointKind),
            OpenWorld: openWorld,
            SafetyConflict: SafetyHints.Conflict(classSafety, actionSafety));
    }

    // [McpTool(AlwaysListed)] (#28): an explicit action value wins over the class default.
    private static bool ReadAlwaysListed(AttributeData? actionAttr, AttributeData? classAttr)
    {
        static bool? Read(AttributeData? attr)
        {
            if (attr is null) return null;
            foreach (var kv in attr.NamedArguments)
                if (kv.Key == "AlwaysListed" && kv.Value.Value is bool b)
                    return b;
            return null;
        }
        return Read(actionAttr) ?? Read(classAttr) ?? false;
    }

    // The tool's outputSchema type (issue #22): off with [McpTool(StructuredOutput = false)] and when
    // [McpToolOutput] shaping is on, because a shaped answer no longer matches the result type's schema.
    private static OutputSchemaInfo? ResolveOutputSchema(
        IMethodSymbol method, AttributeData? actionAttr, AttributeData? classAttr,
        int? maxLength, string[] fields, int? maxItems)
    {
        if (maxLength.HasValue || fields.Length > 0 || maxItems.HasValue) return null;
        if (!StructuredOutput.Enabled(actionAttr, classAttr)) return null;
        return StructuredOutput.Resolve(method.ReturnType, method, method.ContainingAssembly);
    }

    // Reads Category/Keywords/Priority from [McpTool]. Category on the controller class is a
    // default for its actions (the action value wins); Keywords and Priority are method-level
    // only, since a class-wide keyword or boost would apply equally to every action and not help
    // tell them apart. classAttr is null for minimal-API handlers.
    private static (string? Category, string[] Keywords, int Priority) GetDiscoverability(
        AttributeData? actionAttr, AttributeData? classAttr)
    {
        var category = NamedString(actionAttr, "Category");
        if (string.IsNullOrWhiteSpace(category))
            category = NamedString(classAttr, "Category");

        var keywords = Array.Empty<string>();
        if (actionAttr is not null)
        {
            var kwArg = actionAttr.NamedArguments.FirstOrDefault(kv => kv.Key == "Keywords");
            if (kwArg.Key == "Keywords" && !kwArg.Value.IsNull && kwArg.Value.Kind == TypedConstantKind.Array)
                keywords = NormalizeKeywords(kwArg.Value.Values.Select(v => v.Value as string));
        }

        var priority = actionAttr?.NamedArguments
            .FirstOrDefault(kv => kv.Key == "Priority").Value.Value is int p ? p : 0;

        return (string.IsNullOrWhiteSpace(category) ? null : category!.Trim(), keywords, priority);
    }

    private static string? NamedString(AttributeData? attr, string name) =>
        attr?.NamedArguments.FirstOrDefault(kv => kv.Key == name).Value.Value as string;

    // [McpTool(TimeoutSeconds)] (#27): a positive action value wins, else a positive class value;
    // zero or negative means unset. classAttr is null for minimal-API handlers.
    private static int? ResolveTimeoutSeconds(AttributeData? actionAttr, AttributeData? classAttr) =>
        PositiveOrNull(NamedInt(actionAttr, "TimeoutSeconds")) ?? PositiveOrNull(NamedInt(classAttr, "TimeoutSeconds"));

    private static int NamedInt(AttributeData? attr, string name) =>
        attr?.NamedArguments.FirstOrDefault(kv => kv.Key == name).Value.Value is int i ? i : 0;

    private static int? PositiveOrNull(int value) => value > 0 ? value : null;

    // Trims, drops blanks and removes case-insensitive duplicates while keeping declaration order.
    private static string[] NormalizeKeywords(System.Collections.Generic.IEnumerable<string?> raw)
    {
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new System.Collections.Generic.List<string>();
        foreach (var k in raw)
        {
            if (string.IsNullOrWhiteSpace(k)) continue;
            var t = k!.Trim();
            if (seen.Add(t)) result.Add(t);
        }
        return result.ToArray();
    }

    // Tool input parameters (CancellationToken excluded) that have neither an XML <param>
    // description nor a [Description] attribute on the parameter itself. Feeds MCPGEN005.
    private static string[] GetUndescribedParameters(
        System.Collections.Generic.IEnumerable<IParameterSymbol> parameters,
        System.Collections.Generic.Dictionary<string, string> xmlDescriptions,
        INamedTypeSymbol? cancellationTokenType)
    {
        return parameters
            .Where(p => !IsCancellationToken(p.Type, cancellationTokenType))
            .Where(p => !(xmlDescriptions.TryGetValue(p.Name, out var d) && !string.IsNullOrWhiteSpace(d)))
            .Where(p => !HasDescriptionAttribute(p))
            .Select(p => p.Name)
            .ToArray();
    }

    private static bool HasDescriptionAttribute(IParameterSymbol p) =>
        p.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DescriptionAttribute" &&
            a.ConstructorArguments.Length > 0 &&
            a.ConstructorArguments[0].Value is string s &&
            !string.IsNullOrWhiteSpace(s));

    private static bool IsCancellationToken(ITypeSymbol type, INamedTypeSymbol? cancellationTokenType)
    {
        // Unwrap Nullable<CancellationToken> so `CancellationToken?` is caught too.
        if (type is INamedTypeSymbol { IsGenericType: true } nullable &&
            nullable.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T)
            type = nullable.TypeArguments[0];

        if (cancellationTokenType is not null)
            return SymbolEqualityComparer.Default.Equals(type, cancellationTokenType);

        // Fallback if the symbol cannot be resolved from the compilation.
        return type.ToDisplayString() == "System.Threading.CancellationToken";
    }

    private static (int? MaxLength, string[] Fields, int? MaxItems) GetOutputShaping(IMethodSymbol method)
    {
        var attr = method.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString() == "McpIt.McpToolOutputAttribute");
        if (attr is null)
            return (null, [], null);

        int? maxLength = null;
        var maxArg = attr.NamedArguments.FirstOrDefault(kv => kv.Key == "MaxLength");
        if (maxArg.Key == "MaxLength" && maxArg.Value.Value is int m && m > 0)
            maxLength = m;

        var fields = System.Array.Empty<string>();
        var fieldsArg = attr.NamedArguments.FirstOrDefault(kv => kv.Key == "Fields");
        if (fieldsArg.Key == "Fields" && !fieldsArg.Value.IsNull)
        {
            fields = fieldsArg.Value.Values
                .Select(v => v.Value as string)
                .Where(s => !string.IsNullOrEmpty(s))
                .Select(s => s!)
                .ToArray();
        }

        int? maxItems = null;
        var maxItemsArg = attr.NamedArguments.FirstOrDefault(kv => kv.Key == "MaxItems");
        if (maxItemsArg.Key == "MaxItems" && maxItemsArg.Value.Value is int mi && mi > 0)
            maxItems = mi;

        return (maxLength, fields, maxItems);
    }

    // Parses <param name="x">description</param> entries from the method's XML doc comment.
    // Returns an empty dictionary on any parse failure (best-effort, null-safe).
    private static System.Collections.Generic.Dictionary<string, string> GetXmlParamDescriptions(IMethodSymbol method)
    {
        var result = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal);
        var xml = method.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml)) return result;
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var paramEl in doc.Descendants("param"))
            {
                var name = paramEl.Attribute("name")?.Value;
                var text = DocText.Render(paramEl);
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(text))
                    result[name!] = text;
            }
        }
        catch
        {
            // Best-effort: return whatever was collected so far.
        }
        return result;
    }

    // Converts a PascalCase method name to a human-friendly title by inserting spaces
    // before each uppercase letter that follows a lowercase letter or digit.
    // Example: "GetOrderById" -> "Get Order By Id".
    private static string DeriveTitle(string methodName)
    {
        if (string.IsNullOrEmpty(methodName)) return methodName;
        return Regex.Replace(methodName, @"(?<=[a-z0-9])([A-Z])", " $1");
    }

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
        return ("GET", string.Empty);
    }

    private static AttributeData? GetClassMcpAttribute(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString() == "McpIt.McpToolAttribute");

    // Internal so McpToolGenerator can reuse it for MapGroup prefix assembly.
    internal static string CombineRoutes(string prefix, string suffix)
    {
        prefix = prefix.Trim('/');
        suffix = suffix.Trim('/');
        if (prefix.Length == 0) return suffix;
        if (suffix.Length == 0) return prefix;
        return $"{prefix}/{suffix}";
    }

    // Effective API version for URL-segment versioning, read from attributes already on the code.
    // Priority: method [MapToApiVersion] > method [ApiVersion] > controller [ApiVersion].
    // Matched by simple type name so it works for both the modern Asp.Versioning package and the
    // legacy Microsoft.AspNetCore.Mvc.Versioning one. Returns null when nothing is declared.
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

    // Replaces a {version:apiVersion} style token with the resolved version. No-op when there
    // is no token (non-versioned apps) or nothing was resolved (a warning is raised elsewhere).
    private static string SubstituteApiVersionToken(string route, string? version)
    {
        if (version is null || route.IndexOf("apiVersion", StringComparison.OrdinalIgnoreCase) < 0)
            return route;
        return Regex.Replace(route, @"\{[^{}]*:apiVersion[^{}]*\}", FormatVersionSegment(version), RegexOptions.IgnoreCase);
    }

    // URL-segment convention is major-only when the minor is zero (/v1/ not /v1.0/); the apiVersion
    // route constraint accepts /v1/ for a "1.0" declaration. A non-zero minor is preserved (/v2.1/).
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
        catch
        {
            return null;
        }
    }

    private static string? GetDescriptionAttribute(IMethodSymbol method)
    {
        var attr = method.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DescriptionAttribute");
        if (attr is { ConstructorArguments.Length: > 0 })
            return attr.ConstructorArguments[0].Value as string;
        return null;
    }

    private static string ToCamelCase(string s) =>
        string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s.Substring(1);

    // Walks the base-type chain to check for ControllerBase inheritance.
    // Matched by fully-qualified name so the check works even when the MVC
    // assembly is not the exact same reference version loaded here.
    private static bool InheritsFromControllerBase(INamedTypeSymbol type)
    {
        var current = type.BaseType;
        while (current is not null)
        {
            if (current.ToDisplayString() == "Microsoft.AspNetCore.Mvc.ControllerBase")
                return true;
            current = current.BaseType;
        }
        return false;
    }

    // ---------------------------------------------------------------------------
    // Lambda-from-syntax path: builds an EndpointModel from an inline lambda
    // passed to a Delegate-typed Map* overload (the real ASP.NET Core shape).
    // Roslyn's GetSymbolInfo returns null for such lambdas, so we derive
    // everything from the lambda expression's own syntax and SemanticModel.
    //
    // Constraints:
    //   - Lambda must carry [McpTool] in its AttributeLists; otherwise null.
    //   - All lambda parameters must have explicit type declarations; a param
    //     without an explicit type causes the entire endpoint to be skipped
    //     (returns null) since the type cannot be classified.
    //   - ParameterClassifier.Classify is called unchanged for each resolved param.
    //   - Lambdas have no XML doc comments; description comes from [Description]
    //     attribute syntax only (empty otherwise, which triggers MCPGEN001).
    // ---------------------------------------------------------------------------
    // classNameOverride: caller-supplied name derived from verb + sanitized route +
    //   containing type; avoids relying on the compiler-generated lambda method name.
    // toolNameHint: route-derived fallback tool name used when no explicit
    //   McpTool(Name=...) is set.
    public static EndpointModel? BuildFromLambda(
        LambdaExpressionSyntax lambda,
        string verb,
        string route,
        SemanticModel semanticModel,
        Compilation compilation,
        string? classNameOverride = null,
        string? toolNameHint = null,
        System.Threading.CancellationToken ct = default)
    {
        // Locate [McpTool] in the lambda's AttributeLists; reject unmarked lambdas.
        var mcpAttrSyntax = FindMcpToolAttributeSyntax(lambda, semanticModel);
        if (mcpAttrSyntax is null) return null;

        // Read McpTool named args directly from syntax (no IMethodSymbol available here).
        var explicitName     = ReadAttrStringArg(mcpAttrSyntax, "Name");
        var explicitTitle    = ReadAttrStringArg(mcpAttrSyntax, "Title");
        var allowDestructive = ReadAttrBoolArg(mcpAttrSyntax, "AllowDestructive");
        var requiredScope    = ReadAttrStringArg(mcpAttrSyntax, "RequiredScope");
        var category         = ReadAttrStringArg(mcpAttrSyntax, "Category");
        var keywords         = NormalizeKeywords(ReadAttrStringArrayArg(mcpAttrSyntax, "Keywords", semanticModel, ct));
        var priority         = ReadAttrIntArg(mcpAttrSyntax, "Priority", semanticModel, ct);

        // Resolve enclosing namespace through the semantic model.
        var ns = GetLambdaNamespace(lambda, semanticModel);

        // Class name: caller-supplied override (verb + route + type) is strongly preferred;
        // the fallback keeps the name valid when context is unavailable.
        var className = classNameOverride ?? $"MinApi_Lambda_{verb}_Tool";

        // Tool name: explicit Name wins; otherwise use the route-derived hint or bare verb.
        var toolName = string.IsNullOrWhiteSpace(explicitName)
            ? (toolNameHint ?? verb.ToLowerInvariant())
            : explicitName!;

        // Collect and resolve lambda parameters; bail out on any unresolvable param.
        var paramSyntaxes = GetLambdaParameterSyntaxes(lambda);
        var ctType = compilation.GetTypeByMetadataName("System.Threading.CancellationToken");

        var parameters = new System.Collections.Generic.List<ParameterModel>();
        var undescribed = new System.Collections.Generic.List<string>();
        var lambdaSymbols = new System.Collections.Generic.List<IParameterSymbol>();
        foreach (var paramSyntax in paramSyntaxes)
        {
            // No explicit type means we cannot determine the kind; skip the endpoint.
            if (paramSyntax.Type is null) return null;

            var paramSym = semanticModel.GetDeclaredSymbol(paramSyntax, ct) as IParameterSymbol;
            if (paramSym is null) return null;
            lambdaSymbols.Add(paramSym);

            if (IsCancellationToken(paramSym.Type, ctType)) continue;
            if (ParameterClassifier.IsBoundOutsideRequest(paramSym, EndpointKind.MinimalApi, verb)) continue;

            parameters.Add(ParameterClassifier.Classify(paramSym, route, EndpointKind.MinimalApi, verb));
            if (!HasDescriptionAttribute(paramSym)) undescribed.Add(paramSym.Name);
        }

        // [McpToolBody(typeof(T))] on the lambda: read from syntax like [McpTool] above.
        string? bodyConflict = null;
        var bodyAttrSyntax = FindAttributeSyntax(lambda, semanticModel, ToolBody.AttributeFqn, "McpToolBody");
        if (bodyAttrSyntax is not null)
        {
            var bodyType = ReadAttrTypeOfArg(bodyAttrSyntax, semanticModel, ct);
            var bodyDescription = ReadAttrStringArg(bodyAttrSyntax, "Description");
            var (withBody, added, conflict) = ToolBody.Apply(parameters.ToArray(), bodyType, bodyDescription);
            parameters = new System.Collections.Generic.List<ParameterModel>(withBody);
            if (added is not null && string.IsNullOrWhiteSpace(bodyDescription)) undescribed.Add(added);
            bodyConflict = conflict;
        }

        // Description: no XML doc on lambdas; check [Description] attribute in syntax.
        var description = GetDescriptionFromLambdaAttrs(lambda, semanticModel);

        var title = string.IsNullOrWhiteSpace(explicitTitle)
            ? DeriveTitle(toolName)
            : explicitTitle!;

        // Safety hints (#36) from syntax; lambdas have no class-level defaults.
        var lambdaSafety = new SafetyArgs(
            ReadOnly: ReadAttrNullableBoolArg(mcpAttrSyntax, "ReadOnly"),
            Destructive: ReadAttrNullableBoolArg(mcpAttrSyntax, "Destructive"),
            Idempotent: ReadAttrNullableBoolArg(mcpAttrSyntax, "Idempotent"),
            OpenWorld: ReadAttrNullableBoolArg(mcpAttrSyntax, "OpenWorld"),
            AllowDestructive: allowDestructive);
        var (readOnly, destructive, idempotent, openWorld) = SafetyHints.Resolve(verb, SafetyArgs.None, lambdaSafety);

        return new EndpointModel(
            Namespace: ns,
            GeneratedClassName: className,
            ToolName: toolName,
            Description: description,
            HttpMethod: verb,
            RouteTemplate: route,
            Parameters: new EquatableArray<ParameterModel>(parameters.ToArray()),
            ReadOnly: readOnly,
            Destructive: destructive,
            Idempotent: idempotent,
            AllowDestructive: allowDestructive,
            OutputMaxLength: null,
            OutputFields: new EquatableArray<string>(Array.Empty<string>()),
            OutputMaxItems: null,
            Title: title,
            Location: LocationInfo.From(lambda.GetLocation()),
            RequiredScope: requiredScope,
            Category: string.IsNullOrWhiteSpace(category) ? null : category!.Trim(),
            Keywords: new EquatableArray<string>(keywords),
            Priority: priority,
            UndescribedParameters: new EquatableArray<string>(undescribed),
            ToolBodyConflict: bodyConflict,
            OutputSchema: ReadAttrNullableBoolArg(mcpAttrSyntax, "StructuredOutput") == false
                ? null
                : ResolveLambdaOutputSchema(lambda, semanticModel, compilation, ct),
            TimeoutSeconds: PositiveOrNull(ReadAttrIntArg(mcpAttrSyntax, "TimeoutSeconds", semanticModel, ct)),
            AlwaysListed: ReadAttrNullableBoolArg(mcpAttrSyntax, "AlwaysListed") == true,
            Kind: EndpointKind.MinimalApi,
            CanUseToolBody: ParameterClassifier.CanUseToolBody(lambdaSymbols, EndpointKind.MinimalApi),
            OpenWorld: openWorld,
            SafetyConflict: SafetyHints.Conflict(SafetyArgs.None, lambdaSafety));
    }

    // The lambda's return type (issue #22): from its method symbol when Roslyn binds one, otherwise
    // from its natural delegate type (C# 10+), e.g. Func<int, Order> for (int id) => new Order().
    private static OutputSchemaInfo? ResolveLambdaOutputSchema(
        LambdaExpressionSyntax lambda, SemanticModel semanticModel, Compilation compilation,
        System.Threading.CancellationToken ct)
    {
        var symbol = semanticModel.GetSymbolInfo(lambda, ct).Symbol as IMethodSymbol;
        var returnType = symbol?.ReturnType
            ?? (semanticModel.GetTypeInfo(lambda, ct).Type as INamedTypeSymbol)?.DelegateInvokeMethod?.ReturnType;
        return StructuredOutput.Resolve(returnType, symbol, compilation.Assembly);
    }

    // Reads a bool literal named argument; null when absent or not a bool literal.
    private static bool? ReadAttrNullableBoolArg(AttributeSyntax attr, string argName)
    {
        if (attr.ArgumentList is null) return null;
        foreach (var arg in attr.ArgumentList.Arguments)
        {
            if (arg.NameEquals?.Name.Identifier.Text == argName && arg.Expression is LiteralExpressionSyntax lit)
                return lit.Token.ValueText switch { "true" => true, "false" => false, _ => null };
        }
        return null;
    }

    // Adds the [McpToolBody] argument (if any) to a symbol-based model's parameters. A body
    // argument without a Description joins the MCPGEN005 undescribed list, like an undocumented
    // [FromBody] parameter would.
    private static (ParameterModel[] Parameters, string[] Undescribed, string? Conflict) ApplyToolBody(
        AttributeData? attr, ParameterModel[] parameters, string[] undescribed)
    {
        if (attr is null) return (parameters, undescribed, null);
        var description = ToolBody.ReadDescription(attr);
        var (withBody, added, conflict) = ToolBody.Apply(parameters, ToolBody.ReadType(attr), description);
        if (added is not null && description is null)
            undescribed = undescribed.Concat(new[] { added }).ToArray();
        return (withBody, undescribed, conflict);
    }

    // Finds an attribute by fully-qualified type name in a lambda's AttributeLists, falling back
    // to the simple name (with or without the Attribute suffix / McpIt. prefix) when binding fails.
    private static AttributeSyntax? FindAttributeSyntax(
        LambdaExpressionSyntax lambda, SemanticModel semanticModel, string fqn, string simpleName)
    {
        foreach (var attrList in lambda.AttributeLists)
        foreach (var attr in attrList.Attributes)
        {
            var symInfo = semanticModel.GetSymbolInfo(attr);
            var ctor = (symInfo.Symbol ?? symInfo.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
            if (ctor?.ContainingType?.ToDisplayString() == fqn)
                return attr;

            var attrName = attr.Name.ToString();
            if (attrName == simpleName || attrName == simpleName + "Attribute" ||
                attrName == "McpIt." + simpleName || attrName == "McpIt." + simpleName + "Attribute")
                return attr;
        }
        return null;
    }

    // Reads the type of a positional typeof(T) argument (the first one) from attribute syntax.
    private static ITypeSymbol? ReadAttrTypeOfArg(
        AttributeSyntax attr, SemanticModel semanticModel, System.Threading.CancellationToken ct)
    {
        var first = attr.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals is null && a.NameColon is null)
            ?? attr.ArgumentList?.Arguments.FirstOrDefault(a => a.NameColon is not null);
        if (first?.Expression is not TypeOfExpressionSyntax typeOf) return null;
        return ToolBody.Usable(semanticModel.GetTypeInfo(typeOf.Type, ct).Type);
    }

    // Finds the [McpTool] attribute in a lambda's AttributeLists.
    // Uses the semantic model for accurate type-based matching; falls back to a name check
    // when binding is incomplete (partial compilation).
    private static AttributeSyntax? FindMcpToolAttributeSyntax(
        LambdaExpressionSyntax lambda,
        SemanticModel semanticModel)
    {
        foreach (var attrList in lambda.AttributeLists)
        foreach (var attr in attrList.Attributes)
        {
            // Primary: semantic model verification.
            var symInfo = semanticModel.GetSymbolInfo(attr);
            var ctor = (symInfo.Symbol ?? symInfo.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
            if (ctor?.ContainingType?.ToDisplayString() == "McpIt.McpToolAttribute")
                return attr;

            // Fallback: attribute name when symbol resolution is unavailable.
            var attrName = attr.Name.ToString();
            if (attrName is "McpTool" or "McpToolAttribute"
                         or "McpIt.McpTool" or "McpIt.McpToolAttribute")
                return attr;
        }
        return null;
    }

    // Reads a string literal named argument value from an attribute's argument list.
    // Returns null when the argument is absent or is not a string literal.
    private static string? ReadAttrStringArg(AttributeSyntax attr, string argName)
    {
        if (attr.ArgumentList is null) return null;
        foreach (var arg in attr.ArgumentList.Arguments)
        {
            if (arg.NameEquals?.Name.Identifier.Text == argName &&
                arg.Expression is LiteralExpressionSyntax lit)
                return lit.Token.ValueText;
        }
        return null;
    }

    // Reads a string[] named argument (e.g. Keywords = new[] { "a", "b" }, new string[] { ... }
    // or a collection expression ["a", "b"]) from syntax. Each element is resolved through the
    // semantic model, so const references work too; non-constant elements are skipped.
    private static string?[] ReadAttrStringArrayArg(
        AttributeSyntax attr, string argName, SemanticModel semanticModel, System.Threading.CancellationToken ct)
    {
        if (attr.ArgumentList is null) return Array.Empty<string?>();
        foreach (var arg in attr.ArgumentList.Arguments)
        {
            if (arg.NameEquals?.Name.Identifier.Text != argName) continue;

            System.Collections.Generic.IEnumerable<ExpressionSyntax> elements = arg.Expression switch
            {
                ImplicitArrayCreationExpressionSyntax ia => ia.Initializer.Expressions,
                ArrayCreationExpressionSyntax { Initializer: not null } ac => ac.Initializer!.Expressions,
                CollectionExpressionSyntax ce => ce.Elements.OfType<ExpressionElementSyntax>().Select(e => e.Expression),
                _ => Enumerable.Empty<ExpressionSyntax>()
            };
            return elements
                .Select(e => semanticModel.GetConstantValue(e, ct) is { HasValue: true, Value: string s } ? s : null)
                .ToArray();
        }
        return Array.Empty<string?>();
    }

    // Reads an int named argument (literal, negative literal or const) from syntax; 0 when absent.
    private static int ReadAttrIntArg(
        AttributeSyntax attr, string argName, SemanticModel semanticModel, System.Threading.CancellationToken ct)
    {
        if (attr.ArgumentList is null) return 0;
        foreach (var arg in attr.ArgumentList.Arguments)
        {
            if (arg.NameEquals?.Name.Identifier.Text == argName &&
                semanticModel.GetConstantValue(arg.Expression, ct) is { HasValue: true, Value: int i })
                return i;
        }
        return 0;
    }

    // Reads a bool literal named argument value from an attribute's argument list.
    // Returns false when the argument is absent or not a recognizable bool literal.
    private static bool ReadAttrBoolArg(AttributeSyntax attr, string argName)
    {
        if (attr.ArgumentList is null) return false;
        foreach (var arg in attr.ArgumentList.Arguments)
        {
            if (arg.NameEquals?.Name.Identifier.Text == argName &&
                arg.Expression is LiteralExpressionSyntax lit)
                return lit.Token.ValueText == "true";
        }
        return false;
    }

    // Returns the fully-qualified namespace of the lambda's enclosing type via the
    // semantic model, or empty string for the global namespace.
    private static string GetLambdaNamespace(LambdaExpressionSyntax lambda, SemanticModel semanticModel)
    {
        var parent = lambda.Parent;
        while (parent is not null)
        {
            if (parent is TypeDeclarationSyntax typeDecl)
            {
                var typeSymbol = semanticModel.GetDeclaredSymbol(typeDecl) as INamedTypeSymbol;
                if (typeSymbol is not null)
                {
                    return typeSymbol.ContainingNamespace.IsGlobalNamespace
                        ? string.Empty
                        : typeSymbol.ContainingNamespace.ToDisplayString();
                }
            }
            parent = parent.Parent;
        }
        return string.Empty;
    }

    // Returns the ParameterSyntax list for parenthesized or simple lambda forms.
    private static System.Collections.Generic.IReadOnlyList<ParameterSyntax> GetLambdaParameterSyntaxes(
        LambdaExpressionSyntax lambda)
    {
        if (lambda is ParenthesizedLambdaExpressionSyntax p) return p.ParameterList.Parameters;
        if (lambda is SimpleLambdaExpressionSyntax s) return new[] { s.Parameter };
        return Array.Empty<ParameterSyntax>();
    }

    // Reads a [System.ComponentModel.DescriptionAttribute("...")] value from the lambda's
    // attribute lists. Lambdas carry no XML doc comments so this is the only way to supply
    // a description without using McpTool(Name=...) / McpTool(Title=...).
    private static string? GetDescriptionFromLambdaAttrs(
        LambdaExpressionSyntax lambda,
        SemanticModel semanticModel)
    {
        foreach (var attrList in lambda.AttributeLists)
        foreach (var attr in attrList.Attributes)
        {
            var symInfo = semanticModel.GetSymbolInfo(attr);
            var ctor = (symInfo.Symbol ?? symInfo.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
            if (ctor?.ContainingType?.ToDisplayString() == "System.ComponentModel.DescriptionAttribute" &&
                attr.ArgumentList?.Arguments.Count > 0 &&
                attr.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax lit)
            {
                return lit.Token.ValueText;
            }
        }
        return null;
    }

    // ---------------------------------------------------------------------------
    // Minimal-API path: builds a model from a handler method whose verb and route
    // come from the surrounding MapGet/MapPost/... invocation, not from controller
    // attributes. No class-level route combining or API-version substitution is
    // performed; the caller supplies the complete route string verbatim.
    // The handler MUST carry [McpIt.McpToolAttribute]; callers should verify this
    // before calling, but the method also checks and returns null if absent.
    // ---------------------------------------------------------------------------
    // classNameOverride: when provided (e.g. for lambda handlers with invalid compiler-generated
    //   names), this value is used verbatim instead of the auto-derived "MinApi_Type_Method_Tool".
    // toolNameHint: when provided and no explicit McpTool(Name=...) is set, this value is used
    //   as the MCP tool name instead of the auto-derived camelCase method name. Useful for lambda
    //   handlers whose compiler-generated names are not meaningful.
    public static EndpointModel? BuildFromHandler(
        IMethodSymbol handler,
        string verb,
        string route,
        Compilation compilation,
        string? classNameOverride = null,
        string? toolNameHint = null)
    {
        var mcpAttr = handler.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString() == "McpIt.McpToolAttribute");
        if (mcpAttr is null) return null;

        var ns = handler.ContainingType.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : handler.ContainingType.ContainingNamespace.ToDisplayString();

        // classNameOverride is used for lambda handlers (compiler-generated names are not valid
        // C# identifiers). For method-group handlers the name is derived from the type and method.
        var className = classNameOverride ?? $"MinApi_{handler.ContainingType.Name}_{handler.Name}_Tool";

        var explicitName = mcpAttr.NamedArguments
            .FirstOrDefault(kv => kv.Key == "Name").Value.Value as string;
        // toolNameHint is the route-derived fallback for lambda handlers; it is only used when
        // no explicit Name is provided.
        // A named method-group handler drops a trailing "Async" on Task/ValueTask returns, like a
        // controller action (issue #8); lambdas (toolNameHint set) have no meaningful name.
        var strippedHandlerName = toolNameHint is null ? AsyncSuffix.StrippedName(handler) : null;
        var nameDerived = string.IsNullOrWhiteSpace(explicitName);
        var toolName = nameDerived
            ? (toolNameHint ?? ToCamelCase(strippedHandlerName ?? handler.Name))
            : explicitName!;
        var unstrippedToolName = nameDerived && strippedHandlerName is not null ? ToCamelCase(handler.Name) : null;

        var allowDestructive = mcpAttr.NamedArguments
            .FirstOrDefault(kv => kv.Key == "AllowDestructive").Value.Value is bool b && b;

        var description = GetXmlSummary(handler) ?? GetDescriptionAttribute(handler);
        var handlerSafety = SafetyHints.Read(mcpAttr);
        var (readOnly, destructive, idempotent, openWorld) = SafetyHints.Resolve(verb, SafetyArgs.None, handlerSafety);
        var (outputMaxLength, outputFields, outputMaxItems) = GetOutputShaping(handler);

        var explicitTitle = mcpAttr.NamedArguments
            .FirstOrDefault(kv => kv.Key == "Title").Value.Value as string;
        var titleDerived = string.IsNullOrWhiteSpace(explicitTitle);
        var title = titleDerived
            ? DeriveTitle(strippedHandlerName ?? handler.Name)
            : explicitTitle!;
        var unstrippedTitle = titleDerived && unstrippedToolName is not null ? DeriveTitle(handler.Name) : null;

        var requiredScope = mcpAttr.NamedArguments
            .FirstOrDefault(kv => kv.Key == "RequiredScope").Value.Value as string;

        var (category, keywords, priority) = GetDiscoverability(mcpAttr, classAttr: null);

        var paramDescriptions = GetXmlParamDescriptions(handler);
        var cancellationTokenType = compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
        // Parameters bound from DI or the HTTP context are not tool arguments (#32).
        var requestParameters = handler.Parameters
            .Where(p => !ParameterClassifier.IsBoundOutsideRequest(p, EndpointKind.MinimalApi, verb)).ToArray();
        var undescribed = GetUndescribedParameters(requestParameters, paramDescriptions, cancellationTokenType);

        var parameters = requestParameters
            .Where(p => !IsCancellationToken(p.Type, cancellationTokenType))
            .Select(p =>
            {
                var model = ParameterClassifier.Classify(p, route, EndpointKind.MinimalApi, verb);
                if (paramDescriptions.TryGetValue(p.Name, out var desc) && !string.IsNullOrWhiteSpace(desc))
                    model = model with { Description = desc };
                return model;
            })
            .ToArray();

        var (bodyParams, bodyUndescribed, bodyConflict) = ApplyToolBody(
            ToolBody.Find(handler), parameters, undescribed);
        parameters = bodyParams;
        undescribed = bodyUndescribed;

        return new EndpointModel(
            Namespace: ns,
            GeneratedClassName: className,
            ToolName: toolName,
            Description: description,
            HttpMethod: verb,
            RouteTemplate: route,
            Parameters: new EquatableArray<ParameterModel>(parameters),
            ReadOnly: readOnly,
            Destructive: destructive,
            Idempotent: idempotent,
            AllowDestructive: allowDestructive,
            OutputMaxLength: outputMaxLength,
            OutputFields: new EquatableArray<string>(outputFields),
            OutputMaxItems: outputMaxItems,
            Title: title,
            Location: LocationInfo.From(handler.Locations.FirstOrDefault() ?? Location.None),
            RequiredScope: requiredScope,
            Category: category,
            Keywords: new EquatableArray<string>(keywords),
            Priority: priority,
            UndescribedParameters: new EquatableArray<string>(undescribed),
            UnstrippedToolName: unstrippedToolName,
            UnstrippedTitle: unstrippedTitle,
            ToolBodyConflict: bodyConflict,
            OutputSchema: ResolveOutputSchema(handler, mcpAttr, classAttr: null, outputMaxLength, outputFields, outputMaxItems),
            TimeoutSeconds: ResolveTimeoutSeconds(mcpAttr, classAttr: null),
            AlwaysListed: ReadAlwaysListed(mcpAttr, classAttr: null),
            Kind: EndpointKind.MinimalApi,
            CanUseToolBody: ParameterClassifier.CanUseToolBody(handler.Parameters, EndpointKind.MinimalApi),
            OpenWorld: openWorld,
            SafetyConflict: SafetyHints.Conflict(SafetyArgs.None, handlerSafety));
    }

    /// <summary>
    /// Applies the keep-suffix-on-collision rule (issue #8) to one tool against the name table of
    /// every tool in the assembly: a tool whose derived name dropped "Async" reverts to the
    /// suffixed name and title when the stripped name equals another tool's name.
    /// </summary>
    public static EndpointModel ResolveAsyncSuffix(
        EndpointModel model, System.Collections.Generic.IEnumerable<ToolNameEntry> allTools) =>
        AsyncSuffix.KeepsSuffix(model.ToolName, model.UnstrippedToolName, allTools)
            ? model.WithAsyncSuffixKept()
            : model;
}
