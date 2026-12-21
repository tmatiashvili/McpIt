using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

public static partial class ParameterClassifier
{
    // Fully-qualified format WITHOUT special-type keywords (so int -> global::System.Int32),
    // but keeping nullable reference type annotations (so string? stays string?).
    private static readonly SymbolDisplayFormat TypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            (SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
                & ~SymbolDisplayMiscellaneousOptions.UseSpecialTypes)
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    // Formats a type exactly as Classify does for a parameter (used for [McpToolBody] types).
    internal static string FormatType(ITypeSymbol type) => type.ToDisplayString(TypeFormat);

    // The generated tool's parameter type. An IEnumerable<T> parameter becomes T[] (#32): the MCP
    // SDK binds a tool parameter whose type DI reports as a service from DI instead of the call's
    // arguments, and IServiceProviderIsService says yes for every IEnumerable<T>, so the argument
    // would vanish from the input schema and the endpoint would always get an empty collection.
    private static string ToolArgumentType(IParameterSymbol p)
    {
        if (p.Type is INamedTypeSymbol { IsGenericType: true } named &&
            named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
        {
            var array = FormatType(named.TypeArguments[0]) + "[]";
            return p.Type.NullableAnnotation == NullableAnnotation.Annotated ? array + "?" : array;
        }
        return p.Type.ToDisplayString(TypeFormat);
    }

    /// <summary>
    /// Classifies one endpoint parameter. <paramref name="kind"/> and <paramref name="httpMethod"/>
    /// decide where a parameter without a binding attribute goes (#32).
    /// </summary>
    public static ParameterModel Classify(IParameterSymbol p, string route, EndpointKind kind, string httpMethod)
    {
        var typeName = ToolArgumentType(p);
        var constraints = ExtractConstraints(p);
        var description = GetDescriptionAttribute(p);

        // File uploads and [FromForm] arguments are sent as multipart/form-data parts (#23).
        if (TryClassifyForm(p, typeName, route, description, constraints, kind) is { } form)
            return form;

        // (#33) A route or query value parsed by the type itself (TryParse, IParsable<T>, a
        // TypeConverter on controllers) is a string argument, sent verbatim.
        var stringType = StringArgumentType(p, kind);

        // Complex [FromQuery] / [AsParameters] arguments are flattened into query pairs (#15).
        var asParameters = HasAttribute(p, AsParametersAttributeFqn);
        var fromQuery = FindAttribute(p, FromQueryAttributeFqn);
        // (#32) So is an unattributed object on a controller without [ApiController].
        var plainControllerObject = IsPlainControllerObject(p, route, kind);
        if (asParameters || plainControllerObject || (fromQuery is not null && !HasAttribute(p, FromBodyAttributeFqn)))
        {
            var explicitName = fromQuery is null ? null : NamedString(fromQuery, "Name");
            if (asParameters || plainControllerObject || (IsComplex(p.Type) && !IsParseableCollection(p.Type, kind) && !IsParseable(p.Type, kind)))
                return ClassifyFlattened(p, typeName, route, kind, asParameters, explicitName, description, constraints);

            var (qType, qDefault) = StringOptionality(
                Optionality(p, stringType ?? typeName, ParameterSource.Query, route), stringType);
            return new ParameterModel(p.Name, qType, ParameterSource.Query, description, constraints, qDefault,
                WireName: string.IsNullOrEmpty(explicitName) ? null : EscapeKey(explicitName!),
                StringBound: stringType is not null);
        }

        var (source, inferredBody) = DetermineSource(p, route, kind, httpMethod);
        var argumentType = source is ParameterSource.Route or ParameterSource.Query ? stringType : null;
        var (emittedType, defaultValue) = StringOptionality(
            Optionality(p, argumentType ?? typeName, source, route), argumentType);
        // [ModelBinder(Name = "...")] names the value a custom binder reads.
        var binderName = source == ParameterSource.Query && IsCustomBinderInterface(p, kind)
            ? NamedString(FindAttribute(p, ModelBinderAttributeFqn)!, "Name")
            : null;
        return new ParameterModel(p.Name, emittedType, source, Description: description,
            Constraints: constraints, DefaultValue: defaultValue, InferredBody: inferredBody,
            WireName: source == ParameterSource.Route ? RouteAlias(p)
                : string.IsNullOrEmpty(binderName) ? null : EscapeKey(binderName!),
            StringBound: argumentType is not null);
    }

    // A string argument for a parseable value (#33) whose declared default is `default` (a struct)
    // or null becomes `string? x = null`: the generated code must not assign null to a non-nullable
    // string, and a value left out is then not sent, so the endpoint applies its own default.
    private static (string TypeName, string? DefaultValue) StringOptionality(
        (string TypeName, string? DefaultValue) optionality, string? stringType) =>
        stringType is not null && optionality.DefaultValue is "default" or "null"
            ? (MakeNullable(optionality.TypeName), "null")
            : optionality;

    // A complex [FromQuery] / [AsParameters] / plain-controller object, flattened into query pairs
    // (#15, #32). When one of its members is parsed from one string (#33), the tool takes a
    // generated mirror of the object instead, with such members as strings; the mirror keeps the
    // member names, so the same member-access chains read it.
    private static ParameterModel ClassifyFlattened(IParameterSymbol p, string typeName, string route, EndpointKind kind,
        bool asParameters, string? explicitName, string? description, string? constraints)
    {
        var (flatType, flatDefault) = Optionality(p, typeName, ParameterSource.Query, route);
        // MVC creates a complex [FromQuery] object even when no key matches, so the
        // argument is optional. [AsParameters] members bind on their own (minimal APIs
        // require non-nullable ones), so it keeps its declared optionality.
        if (!asParameters && flatDefault is null && !IsExplicitlyRequired(p))
            (flatType, flatDefault) = (MakeNullable(typeName), "null");
        var rootOp = p.Type.IsReferenceType || IsNullableValueType(p.Type) || flatDefault == "null" ? "?." : ".";
        var keyPrefix = asParameters || string.IsNullOrEmpty(explicitName) ? string.Empty : EscapeKey(explicitName!) + ".";
        var className = PascalCase(p.Name) + "Query";

        var members = new List<QueryMember>();
        var classes = new List<FormMirrorClass>();
        var parseable = false;
        var properties = Flatten(p.Type, rootOp, keyPrefix, route, asParameters, kind, depth: 0,
            new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), members, className, classes, ref parseable);
        if (!parseable)
            return new ParameterModel(p.Name, flatType, ParameterSource.Query, description,
                constraints, flatDefault, Members: new Internal.EquatableArray<QueryMember>(members), IsFlattened: true);

        // The mirror is a class: read it with ?. whatever the declared type was.
        members.Clear();
        classes.Clear();
        properties = Flatten(p.Type, "?.", keyPrefix, route, asParameters, kind, depth: 0,
            new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), members, className, classes, ref parseable);
        var mirrorType = flatType.EndsWith("?", System.StringComparison.Ordinal) || flatDefault is "null" or "default"
            ? className + "?"
            : className;
        var mirrorDefault = flatDefault is "default" ? "null" : flatDefault;
        return new ParameterModel(p.Name, mirrorType, ParameterSource.Query, description,
            RequiredOnly(constraints), mirrorDefault, Members: new Internal.EquatableArray<QueryMember>(members), IsFlattened: true,
            FormModelClass: className,
            FormModelProperties: new Internal.EquatableArray<FormModelProperty>(properties.ToArray()),
            FormNestedClasses: classes.Count == 0 ? default : new Internal.EquatableArray<FormMirrorClass>(classes.ToArray()));
    }

    // ---------------------------------------------------------------------------
    // Flattening of complex [FromQuery] / [AsParameters] arguments (issue #15), mirroring model
    // binding: public settable properties (for [AsParameters] also constructor-bound ones), named
    // by [FromQuery(Name)] / [FromRoute(Name)] / [BindProperty(Name)] / [ModelBinder(Name)];
    // simple values and collections of simple values become pairs (collections repeat the key);
    // nested classes recurse with a "Parent." key prefix for [FromQuery] (MVC only). [BindNever],
    // [FromBody], [FromServices], [FromHeader] and [FromForm] members are skipped. For
    // [AsParameters], members named in the route template fill the route instead.
    // ---------------------------------------------------------------------------

    private const string AsParametersAttributeFqn = "Microsoft.AspNetCore.Http.AsParametersAttribute";
    private const string FromQueryAttributeFqn = "Microsoft.AspNetCore.Mvc.FromQueryAttribute";
    private const string FromBodyAttributeFqn = "Microsoft.AspNetCore.Mvc.FromBodyAttribute";
    private const string FromRouteAttributeFqn = "Microsoft.AspNetCore.Mvc.FromRouteAttribute";

    private static readonly HashSet<string> NameAttributes = new()
    {
        FromQueryAttributeFqn, FromRouteAttributeFqn,
        "Microsoft.AspNetCore.Mvc.BindPropertyAttribute", "Microsoft.AspNetCore.Mvc.ModelBinderAttribute",
    };

    private static readonly HashSet<string> SkippedMemberAttributes = new()
    {
        "Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute", FromBodyAttributeFqn,
        "Microsoft.AspNetCore.Mvc.FromServicesAttribute", "Microsoft.AspNetCore.Mvc.FromHeaderAttribute",
        "Microsoft.AspNetCore.Mvc.FromFormAttribute", "Microsoft.AspNetCore.Http.FromKeyedServicesAttribute",
        "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute",
    };

    private const int MaxFlattenDepth = 3;

    // Adds the query members of `type` and returns the properties of its mirror class (#33): the
    // members that are sent, with members parsed from one string as strings, other values made
    // nullable unless required, and recursed objects as nested mirror classes (added to
    // `classes`). `parseable` is set when a member is parsed from one string; only then is the
    // mirror used. A member that is not sent is not in the mirror either.
    private static List<FormModelProperty> Flatten(ITypeSymbol type, string accessPrefix, string keyPrefix, string route,
        bool asParameters, EndpointKind kind, int depth, HashSet<ITypeSymbol> visiting, List<QueryMember> members,
        string className, List<FormMirrorClass> classes, ref bool parseable)
    {
        var properties = new List<FormModelProperty>();
        type = UnwrapNullable(type);
        if (!visiting.Add(type)) return properties;

        foreach (var (prop, attributes) in BindableProperties(type, asParameters))
        {
            if (attributes.Any(a => SkippedMemberAttributes.Contains(a.AttributeClass?.ToDisplayString() ?? string.Empty)))
                continue;

            var name = attributes
                .Where(a => NameAttributes.Contains(a.AttributeClass?.ToDisplayString() ?? string.Empty))
                .Select(a => NamedString(a, "Name"))
                .FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? prop.Name;
            var access = accessPrefix + Identifier(prop.Name);

            var required = attributes.Any(a => AttributeName(a) is RequiredAttributeFqn or BindRequiredAttributeFqn)
                || (prop.Type.IsReferenceType && prop.NullableAnnotation == NullableAnnotation.NotAnnotated);
            var stringType = MemberStringType(prop.Type, kind, required);
            if (stringType is not null) parseable = true;
            FormModelProperty Mirror(string memberType, bool keepConstraints = true)
            {
                var memberConstraints = ExtractConstraints(prop);
                return new FormModelProperty(Identifier(prop.Name), memberType, PropertyDescription(prop),
                    keepConstraints ? memberConstraints : RequiredOnly(memberConstraints), required);
            }

            var routeBound = attributes.Any(a => a.AttributeClass?.ToDisplayString() == FromRouteAttributeFqn)
                || RouteTokens.FindParameter(route, name) is not null;
            if (asParameters && routeBound)
            {
                members.Add(new QueryMember(name, access, IsRoute: true));
                properties.Add(Mirror(stringType ?? MemberType(prop.Type, required)));
                continue;
            }

            if (stringType is not null || IsSimpleScalar(prop.Type) || IsSimpleCollection(prop.Type))
            {
                members.Add(new QueryMember(keyPrefix + EscapeKey(name), access));
                properties.Add(Mirror(stringType ?? MemberType(prop.Type, required)));
                continue;
            }

            // Collections of objects are skipped (#32 review): MVC binds them only from indexed keys
            // (Items[0].Name), and recursing would send the collection's own properties (Capacity).
            if (!asParameters && depth + 1 < MaxFlattenDepth &&
                prop.Type.IsReferenceType && prop.Type.TypeKind == TypeKind.Class && !IsCollection(prop.Type))
            {
                var nestedClass = className + PascalCase(prop.Name);
                var nested = Flatten(prop.Type, access + "?.", keyPrefix + EscapeKey(name) + ".", route,
                    asParameters, kind, depth + 1, visiting, members, nestedClass, classes, ref parseable);
                classes.Add(new FormMirrorClass(nestedClass, new Internal.EquatableArray<FormModelProperty>(nested.ToArray())));
                properties.Add(Mirror(required ? nestedClass : nestedClass + "?", keepConstraints: false));
            }
        }

        visiting.Remove(type);
        return properties;
    }

    // The mirror type of a member parsed from one string (#33): string or string[], nullable
    // unless required. Null for any other member.
    private static string? MemberStringType(ITypeSymbol type, EndpointKind kind, bool required)
    {
        var nullable = required ? string.Empty : "?";
        if (IsCustomParseable(type, kind)) return "global::System.String" + nullable;
        if (ElementType(type) is { } element && !IsSimpleCollection(type) && IsCustomParseable(element, kind))
            return "global::System.String[]" + nullable;
        return null;
    }

    // Public instance properties model binding can set, base class members first. For
    // [AsParameters] a get-only property bound through a constructor parameter counts too, and
    // that parameter's attributes apply (record positional parameters carry them).
    private static IEnumerable<(IPropertySymbol Property, AttributeData[] Attributes)> BindableProperties(
        ITypeSymbol type, bool asParameters)
    {
        var chain = new List<ITypeSymbol>();
        for (var t = type; t is not null && t.SpecialType != SpecialType.System_Object && t.SpecialType != SpecialType.System_ValueType; t = t.BaseType)
            chain.Insert(0, t);

        var ctorParams = asParameters && type is INamedTypeSymbol named
            ? named.InstanceConstructors
                .Where(c => c.DeclaredAccessibility == Accessibility.Public)
                .OrderByDescending(c => c.Parameters.Length)
                .FirstOrDefault()?.Parameters ?? ImmutableArrayEmpty
            : ImmutableArrayEmpty;

        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var t in chain)
        foreach (var prop in t.GetMembers().OfType<IPropertySymbol>())
        {
            if (prop.IsStatic || prop.IsIndexer || prop.DeclaredAccessibility != Accessibility.Public) continue;
            if (prop.GetMethod is not { DeclaredAccessibility: Accessibility.Public }) continue;

            var ctorParam = ctorParams.FirstOrDefault(cp =>
                string.Equals(cp.Name, prop.Name, System.StringComparison.OrdinalIgnoreCase));
            var settable = prop.SetMethod is { DeclaredAccessibility: Accessibility.Public };
            if (!settable && ctorParam is null) continue;
            if (!seen.Add(prop.Name)) continue;

            var attributes = prop.GetAttributes().AsEnumerable();
            if (ctorParam is not null) attributes = attributes.Concat(ctorParam.GetAttributes());
            yield return (prop, attributes.ToArray());
        }
    }

    private static readonly System.Collections.Immutable.ImmutableArray<IParameterSymbol> ImmutableArrayEmpty =
        System.Collections.Immutable.ImmutableArray<IParameterSymbol>.Empty;

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type) =>
        IsNullableValueType(type) ? ((INamedTypeSymbol)type).TypeArguments[0] : type;

    // A value model binding reads from one string: C# special types, enums and the framework
    // structs in SimpleFrameworkTypes, optionally nullable.
    private static bool IsSimpleScalar(ITypeSymbol type)
    {
        type = UnwrapNullable(type);
        return (type.SpecialType != SpecialType.None && type.SpecialType != SpecialType.System_Object)
            || type.TypeKind == TypeKind.Enum
            || IsSimpleFramework(type);
    }

    // T[], List<T>, IEnumerable<T>, ... of a simple T (not string): sent as repeated keys.
    private static bool IsSimpleCollection(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String) return false;
        if (type is IArrayTypeSymbol array) return IsSimpleScalar(array.ElementType);
        if (type is not INamedTypeSymbol named) return false;
        var enumerable = named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
            ? named
            : named.AllInterfaces.FirstOrDefault(i =>
                i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        return enumerable is not null && IsSimpleScalar(enumerable.TypeArguments[0]);
    }

    internal static string Identifier(string name) =>
        Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None
            ? "@" + name
            : name;

    private static string EscapeKey(string key) => System.Uri.EscapeDataString(key);

    private static AttributeData? FindAttribute(IParameterSymbol p, string fqn) =>
        p.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == fqn);

    private static string? NamedString(AttributeData attr, string name) =>
        attr.NamedArguments.FirstOrDefault(kv => kv.Key == name).Value.Value as string;

    private static bool IsExplicitlyRequired(IParameterSymbol p) =>
        HasAttribute(p, RequiredAttributeFqn) || HasAttribute(p, BindRequiredAttributeFqn);

    // ---------------------------------------------------------------------------
    // Optional parameters (issue #16). A parameter is optional when MVC would not require it:
    // it has a default value, is a nullable value type, is an annotated nullable reference type,
    // or is a reference type in a nullable-oblivious context (not for [FromBody], which MVC still
    // requires there). Route parameters are optional only for {x?} / {x=default} tokens.
    // [Required] and [BindRequired] always keep a parameter required. An optional parameter gets
    // a default value in the generated signature, so the MCP SDK leaves it out of "required" and
    // accepts a call without it; a reference/value type defaulting to null becomes nullable.
    // ---------------------------------------------------------------------------

    private const string RequiredAttributeFqn = "System.ComponentModel.DataAnnotations.RequiredAttribute";
    private const string BindRequiredAttributeFqn = "Microsoft.AspNetCore.Mvc.ModelBinding.BindRequiredAttribute";

    private static (string TypeName, string? DefaultValue) Optionality(
        IParameterSymbol p, string typeName, ParameterSource source, string route)
    {
        if (HasAttribute(p, RequiredAttributeFqn) || HasAttribute(p, BindRequiredAttributeFqn))
            return (typeName, null);

        if (source == ParameterSource.Route)
        {
            var token = RouteTokens.FindParameter(route, RouteAlias(p) ?? p.Name);
            if (token is not { CanBeOmitted: true }) return (typeName, null);
            if (p.HasExplicitDefaultValue) return (typeName, FormatDefault(p));
            return (MakeNullable(typeName), "null");
        }

        if (p.HasExplicitDefaultValue)
        {
            var value = FormatDefault(p);
            // `string s = null` in an oblivious context: emit `string? s = null` (no CS8625).
            return (value == "null" ? MakeNullable(typeName) : typeName, value);
        }

        if (IsNullableValueType(p.Type)) return (typeName, "null");

        if (p.Type.IsReferenceType)
        {
            if (p.NullableAnnotation == NullableAnnotation.Annotated) return (MakeNullable(typeName), "null");
            if (p.NullableAnnotation == NullableAnnotation.None && source != ParameterSource.Body)
                return (MakeNullable(typeName), "null");
        }

        return (typeName, null);
    }

    private static bool HasAttribute(IParameterSymbol p, string fqn) =>
        p.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == fqn);

    private static bool IsNullableValueType(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true } g &&
        g.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T;

    private static string MakeNullable(string typeName) =>
        typeName.EndsWith("?", System.StringComparison.Ordinal) ? typeName : typeName + "?";

    // The parameter's compile-time default as a C# expression valid for the generated parameter.
    private static string FormatDefault(IParameterSymbol p)
    {
        var value = p.ExplicitDefaultValue;
        var type = p.Type;
        if (value is null)
            return type.IsReferenceType || IsNullableValueType(type) ? "null" : "default";

        var underlying = IsNullableValueType(type) ? ((INamedTypeSymbol)type).TypeArguments[0] : type;
        if (underlying.TypeKind == TypeKind.Enum)
            return "(" + FormatType(underlying) + ")(" +
                System.Convert.ToString(value, CultureInfo.InvariantCulture) + ")";

        return value switch
        {
            string s => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(s, quote: true),
            char c => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(c, quote: true),
            bool b => b ? "true" : "false",
            float f => float.IsNaN(f) ? "float.NaN"
                : float.IsPositiveInfinity(f) ? "float.PositiveInfinity"
                : float.IsNegativeInfinity(f) ? "float.NegativeInfinity"
                : f.ToString("R", CultureInfo.InvariantCulture) + "F",
            double d => double.IsNaN(d) ? "double.NaN"
                : double.IsPositiveInfinity(d) ? "double.PositiveInfinity"
                : double.IsNegativeInfinity(d) ? "double.NegativeInfinity"
                : d.ToString("R", CultureInfo.InvariantCulture) + "D",
            decimal m => m.ToString(CultureInfo.InvariantCulture) + "M",
            long l => l.ToString(CultureInfo.InvariantCulture) + "L",
            ulong ul => ul.ToString(CultureInfo.InvariantCulture) + "UL",
            uint ui => ui.ToString(CultureInfo.InvariantCulture) + "U",
            _ => System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? "default",
        };
    }

    // [Description("...")] on the action/handler parameter. An XML <param> description, applied
    // by ModelBuilder after classification, takes precedence over it.
    private static string? GetDescriptionAttribute(IParameterSymbol p)
    {
        foreach (var a in p.GetAttributes())
        {
            if (a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DescriptionAttribute" &&
                a.ConstructorArguments.Length > 0 &&
                a.ConstructorArguments[0].Value is string s &&
                !string.IsNullOrWhiteSpace(s))
                return s;
        }
        return null;
    }

    private static string? RouteAlias(IParameterSymbol p)
    {
        if (FindAttribute(p, FromRouteAttributeFqn) is not { } attribute) return null;
        var alias = NamedString(attribute, "Name");
        return string.IsNullOrEmpty(alias) ? null : alias;
    }

    private static (ParameterSource Source, bool InferredBody) DetermineSource(
        IParameterSymbol p, string route, EndpointKind kind, string httpMethod)
    {
        // Matches every token form ({id:int}, {id?}, {id=5}, {**id}) case-insensitively, on the
        // combined controller + action template (issue #13).
        if (RouteTokens.FindParameter(route, RouteAlias(p) ?? p.Name) is not null)
            return (ParameterSource.Route, false);

        if (HasAttribute(p, FromBodyAttributeFqn)) return (ParameterSource.Body, false);

        // Another binding attribute ([FromHeader], [FromServices], ...): unchanged rule.
        if (!IsUnattributed(p))
            return (IsComplex(p.Type) ? ParameterSource.Body : ParameterSource.Query, false);

        // No attribute: where this kind of endpoint binds it (#32).
        return InferSource(p.Type, kind, httpMethod);
    }

    // ---------------------------------------------------------------------------
    // DataAnnotation constraint extraction.
    // Supported set: [Required], [Range], [StringLength], [MinLength], [MaxLength],
    // [RegularExpression]. All other attributes are silently ignored.
    //
    // The produced spec string has the form:
    //   req|range:MIN:MAX|strlen:MIN:MAX|minlen:N|maxlen:N|regex:PATTERN
    // where each segment is optional and they appear in the stable order above.
    // [regex:PATTERN] is always LAST because patterns can themselves contain '|'.
    // ---------------------------------------------------------------------------

    private static string? ExtractConstraints(ISymbol p)
    {
        var reqEntries = new List<string>();
        var rangeEntries = new List<string>();
        var strlenEntries = new List<string>();
        var minlenEntries = new List<string>();
        var maxlenEntries = new List<string>();
        string? regexEntry = null;

        foreach (var attr in p.GetAttributes())
        {
            var fqn = attr.AttributeClass?.ToDisplayString();
            switch (fqn)
            {
                case "System.ComponentModel.DataAnnotations.RequiredAttribute":
                    reqEntries.Add("req");
                    break;

                case "System.ComponentModel.DataAnnotations.RangeAttribute":
                    // Only the (int,int) and (double,double) constructors are reconstructable;
                    // the (Type,string,string) form is skipped.
                    if (attr.ConstructorArguments.Length >= 2)
                    {
                        var minFmt = FormatNumericConstant(attr.ConstructorArguments[0]);
                        var maxFmt = FormatNumericConstant(attr.ConstructorArguments[1]);
                        if (minFmt is not null && maxFmt is not null)
                            rangeEntries.Add($"range:{minFmt}:{maxFmt}");
                    }
                    break;

                case "System.ComponentModel.DataAnnotations.StringLengthAttribute":
                    if (attr.ConstructorArguments.Length >= 1
                        && attr.ConstructorArguments[0].Value is int maxLen)
                    {
                        // MinimumLength is a named (property-set) argument.
                        var minLenRaw = attr.NamedArguments
                            .FirstOrDefault(kv => kv.Key == "MinimumLength").Value.Value;
                        var minLen = minLenRaw as int?;
                        var entry = (minLen.HasValue && minLen.Value > 0)
                            ? $"strlen:{minLen.Value}:{maxLen}"
                            : $"strlen::{maxLen}";
                        strlenEntries.Add(entry);
                    }
                    break;

                case "System.ComponentModel.DataAnnotations.MinLengthAttribute":
                    if (attr.ConstructorArguments.Length >= 1
                        && attr.ConstructorArguments[0].Value is int minLenVal)
                        minlenEntries.Add($"minlen:{minLenVal}");
                    break;

                case "System.ComponentModel.DataAnnotations.MaxLengthAttribute":
                    if (attr.ConstructorArguments.Length >= 1
                        && attr.ConstructorArguments[0].Value is int maxLenVal)
                        maxlenEntries.Add($"maxlen:{maxLenVal}");
                    break;

                case "System.ComponentModel.DataAnnotations.RegularExpressionAttribute":
                    // Stored last: regex pattern can contain '|'.
                    if (attr.ConstructorArguments.Length >= 1
                        && attr.ConstructorArguments[0].Value is string pattern
                        && !string.IsNullOrEmpty(pattern))
                        regexEntry = $"regex:{pattern}";
                    break;
            }
        }

        var parts = new List<string>();
        parts.AddRange(reqEntries);
        parts.AddRange(rangeEntries);
        parts.AddRange(strlenEntries);
        parts.AddRange(minlenEntries);
        parts.AddRange(maxlenEntries);
        if (regexEntry is not null) parts.Add(regexEntry);

        return parts.Count > 0 ? string.Join("|", parts) : null;
    }

    // Formats the numeric value inside a TypedConstant for storage in the spec string.
    // Integers are stored without a decimal point; doubles always include one so the
    // emitter can distinguish the constructor overload to use.
    private static string? FormatNumericConstant(TypedConstant tc)
    {
        return tc.Value switch
        {
            int i    => i.ToString(CultureInfo.InvariantCulture),
            long l   => l.ToString(CultureInfo.InvariantCulture),
            double d => FormatDouble(d),
            float f  => FormatDouble((double)f),
            _        => null
        };
    }

    private static string FormatDouble(double d)
    {
        var s = d.ToString("R", CultureInfo.InvariantCulture);
        // Ensure the stored value always contains a '.' so the emitter knows to use
        // the double constructor overload rather than the int one.
        return s.IndexOf('.') >= 0 ? s : s + ".0";
    }

    private static bool IsComplex(ITypeSymbol type)
    {
        if (type.SpecialType != SpecialType.None) return false; // string, int, bool, etc.
        if (type.TypeKind == TypeKind.Enum) return false;
        if (type is INamedTypeSymbol { IsGenericType: true } g &&
            g.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T)
            return false; // Nullable<primitive>
        if (IsSimpleFramework(type)) return false;
        return type.TypeKind is TypeKind.Class or TypeKind.Struct;
    }

    // Types MVC binds from a single string (they have a string TypeConverter) although they are
    // not C# special types: a Guid or DateTimeOffset argument is a route or query value, never a
    // JSON body (issue #13).
    private static readonly HashSet<string> SimpleFrameworkTypes = new()
    {
        "System.Guid", "System.DateTimeOffset", "System.TimeSpan", "System.DateOnly", "System.TimeOnly",
        "System.Uri", "System.Version", "System.Half", "System.Int128", "System.UInt128",
        "System.Numerics.BigInteger",
    };

    private static bool IsSimpleFramework(ITypeSymbol type) =>
        SimpleFrameworkTypes.Contains(type.ToDisplayString());
}
