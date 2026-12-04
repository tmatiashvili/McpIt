using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

/// <summary>
/// The success type of a tool's endpoint, emitted as the tool's MCP <c>outputSchema</c> (issue #22).
/// <paramref name="TypeName"/> is the fully-qualified C# type for <c>typeof(...)</c>;
/// <paramref name="IsArray"/> is true for a collection, which the MCP C# SDK lists wrapped as
/// <c>{"result": [...]}</c> because MCP structured content must be an object.
/// </summary>
public sealed record OutputSchemaInfo(string TypeName, bool IsArray);

/// <summary>
/// Finds the success type of an action or minimal-API handler (issue #22).
///
/// Supported: <c>T</c>, <c>Task&lt;T&gt;</c> / <c>ValueTask&lt;T&gt;</c>, <c>ActionResult&lt;T&gt;</c>,
/// minimal-API typed results (<c>Ok&lt;T&gt;</c>, <c>Created&lt;T&gt;</c>, <c>Accepted&lt;T&gt;</c>, ...
/// and a <c>Results&lt;...&gt;</c> union with exactly one typed 2xx value), and, for an
/// <c>IActionResult</c> / <c>IResult</c> return, <c>[ProducesResponseType(typeof(T), 2xx)]</c>,
/// <c>[ProducesResponseType&lt;T&gt;(2xx)]</c> or <c>[Produces(typeof(T))]</c> on the method or its class.
///
/// T must be an object (a non-framework class, record or struct that is not abstract and has no
/// custom/polymorphic JSON converter attribute) or a collection (an array or a System.Collections*
/// / user-declared IEnumerable that is not a dictionary). Everything else, such as strings,
/// primitives, dates, byte[], streams, dictionaries, JsonElement, object and file results, gets
/// no output schema: its JSON shape cannot be guaranteed to be an object the schema describes.
/// </summary>
internal static class StructuredOutput
{
    private const string MvcNamespace = "Microsoft.AspNetCore.Mvc";
    private const string HttpResultsNamespace = "Microsoft.AspNetCore.Http.HttpResults";

    // Minimal-API typed results whose single type argument is the 2xx response body.
    private static readonly HashSet<string> TypedSuccessResults = new(StringComparer.Ordinal)
    {
        "Ok", "Created", "CreatedAtRoute", "Accepted", "AcceptedAtRoute", "JsonHttpResult",
    };

    /// <summary>
    /// [McpTool(StructuredOutput = ...)]: an explicit action value wins, then the controller class
    /// value, then the default (on).
    /// </summary>
    public static bool Enabled(AttributeData? actionAttr, AttributeData? classAttr)
    {
        if (ReadBool(actionAttr) is { } action) return action;
        if (ReadBool(classAttr) is { } cls) return cls;
        return true;
    }

    private static bool? ReadBool(AttributeData? attr)
    {
        if (attr is null) return null;
        foreach (var kv in attr.NamedArguments)
            if (kv.Key == "StructuredOutput" && kv.Value.Value is bool b)
                return b;
        return null;
    }

    /// <summary>
    /// The output schema type of <paramref name="returnType"/>, reading [ProducesResponseType] from
    /// <paramref name="method"/> (and its containing type) for an untyped result; null when there is none.
    /// </summary>
    public static OutputSchemaInfo? Resolve(ITypeSymbol? returnType, IMethodSymbol? method, IAssemblySymbol? toolAssembly)
    {
        var success = SuccessType(returnType, method);
        return success is null ? null : Classify(success, toolAssembly);
    }

    private static ITypeSymbol? SuccessType(ITypeSymbol? type, IMethodSymbol? method)
    {
        if (type is null || type.SpecialType == SpecialType.System_Void) return null;

        type = UnwrapTask(type);
        if (type is null) return null;

        if (type is INamedTypeSymbol named && named.IsGenericType)
        {
            if (IsGeneric(named, MvcNamespace, "ActionResult", 1))
                return named.TypeArguments[0];

            if (IsTypedSuccessResult(named))
                return named.TypeArguments[0];

            if (IsGeneric(named, HttpResultsNamespace, "Results", named.Arity))
            {
                var typed = named.TypeArguments
                    .OfType<INamedTypeSymbol>()
                    .Where(IsTypedSuccessResult)
                    .Select(t => t.TypeArguments[0])
                    .Distinct<ITypeSymbol>(SymbolEqualityComparer.Default)
                    .ToList();
                if (typed.Count == 1) return typed[0];
            }
        }

        // An untyped result: the 2xx type comes from [ProducesResponseType] / [Produces].
        if (type.SpecialType == SpecialType.System_Object || IsResultInterface(type))
            return method is null ? null : ProducedType(method);

        return type;
    }

    // Task<T> / ValueTask<T> -> T; a non-generic Task / ValueTask -> null; anything else unchanged.
    private static ITypeSymbol? UnwrapTask(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named &&
            named.Name is "Task" or "ValueTask" &&
            named.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks")
            return named.Arity == 1 ? named.TypeArguments[0] : null;
        return type;
    }

    private static bool IsGeneric(INamedTypeSymbol named, string ns, string name, int arity) =>
        named.Arity == arity && named.Name == name && named.ContainingNamespace?.ToDisplayString() == ns;

    private static bool IsTypedSuccessResult(INamedTypeSymbol named) =>
        named.Arity == 1 && TypedSuccessResults.Contains(named.Name) &&
        named.ContainingNamespace?.ToDisplayString() == HttpResultsNamespace;

    // IActionResult, IResult, or a type implementing either (ObjectResult, FileResult, NoContent, ...).
    private static bool IsResultInterface(ITypeSymbol type)
    {
        static bool Is(ITypeSymbol t) =>
            t.ToDisplayString() is "Microsoft.AspNetCore.Mvc.IActionResult" or "Microsoft.AspNetCore.Http.IResult";
        return Is(type) || type.AllInterfaces.Any(Is);
    }

    // The type declared for the 2xx answer: a 200 entry first, otherwise the single type of all
    // 2xx entries. Method attributes win over the containing class's.
    private static ITypeSymbol? ProducedType(IMethodSymbol method) =>
        ProducedType(method.GetAttributes()) ??
        (method.ContainingType is { } type ? ProducedType(type.GetAttributes()) : null);

    private static ITypeSymbol? ProducedType(IEnumerable<AttributeData> attributes)
    {
        var entries = new List<(int Status, ITypeSymbol Type)>();
        foreach (var attr in attributes)
        {
            if (attr.AttributeClass is not { } cls || cls.ContainingNamespace?.ToDisplayString() != MvcNamespace)
                continue;

            ITypeSymbol? type = null;
            int? status = null;
            if (cls.Name == "ProducesResponseTypeAttribute")
            {
                if (cls.IsGenericType && cls.TypeArguments.Length == 1)
                    type = cls.TypeArguments[0];
                foreach (var arg in attr.ConstructorArguments)
                {
                    if (arg.Kind == TypedConstantKind.Type && arg.Value is ITypeSymbol t) type = t;
                    else if (arg.Value is int s && status is null) status = s;
                }
            }
            else if (cls.Name == "ProducesAttribute")
            {
                status = 200;
                foreach (var arg in attr.ConstructorArguments)
                    if (arg.Kind == TypedConstantKind.Type && arg.Value is ITypeSymbol t) type = t;
            }
            else
            {
                continue;
            }

            foreach (var kv in attr.NamedArguments)
            {
                if (kv.Key == "Type" && kv.Value.Value is ITypeSymbol t) type = t;
                else if (kv.Key == "StatusCode" && kv.Value.Value is int s) status = s;
            }

            if (type is null || type.SpecialType == SpecialType.System_Void || status is not (>= 200 and <= 299))
                continue;
            entries.Add((status.Value, type));
        }

        var ok = entries.FirstOrDefault(e => e.Status == 200);
        if (ok.Type is not null) return ok.Type;
        var distinct = entries.Select(e => e.Type).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default).ToList();
        return distinct.Count == 1 ? distinct[0] : null;
    }

    private static OutputSchemaInfo? Classify(ITypeSymbol type, IAssemblySymbol? toolAssembly)
    {
        if (type.TypeKind == TypeKind.Error) return null;

        if (type is INamedTypeSymbol { IsGenericType: true } nullable &&
            nullable.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T)
            type = nullable.TypeArguments[0];

        if (type.SpecialType != SpecialType.None) return null;

        bool isArray;
        if (type is IArrayTypeSymbol array)
        {
            // byte[] is serialized as a base64 string, not an array.
            if (array.Rank != 1 || array.ElementType.SpecialType == SpecialType.System_Byte) return null;
            isArray = true;
        }
        else if (type is INamedTypeSymbol named)
        {
            if (named.IsAnonymousType || named.IsTupleType) return null;
            if (IsDictionary(named)) return null;

            if (IsEnumerable(named))
            {
                // Collections serialize as JSON arrays. Only BCL collections and the app's own types
                // are trusted to: a third-party IEnumerable (e.g. a JSON DOM type) may not be.
                var ns = named.ContainingNamespace?.ToDisplayString() ?? "";
                if (!ns.StartsWith("System.Collections", StringComparison.Ordinal) && !IsInSource(named))
                    return null;
                isArray = true;
            }
            else
            {
                if (named.TypeKind is not (TypeKind.Class or TypeKind.Struct)) return null;
                if (named.IsAbstract || IsFrameworkType(named) || HasCustomJsonShape(named)) return null;
                isArray = false;
            }
        }
        else
        {
            return null;
        }

        if (!IsAccessible(type, toolAssembly)) return null;

        var display = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)
            .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return new OutputSchemaInfo(display, isArray);
    }

    private static bool IsDictionary(INamedTypeSymbol type)
    {
        static bool Is(INamedTypeSymbol t) =>
            t.ConstructedFrom.ToDisplayString() is
                "System.Collections.Generic.IDictionary<TKey, TValue>" or
                "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>" or
                "System.Collections.IDictionary";
        return Is(type) || type.AllInterfaces.Any(Is);
    }

    private static bool IsEnumerable(INamedTypeSymbol type)
    {
        static bool Is(INamedTypeSymbol t) => t.ToDisplayString() == "System.Collections.IEnumerable";
        return Is(type) || type.AllInterfaces.Any(Is);
    }

    private static bool IsInSource(INamedTypeSymbol type) => type.Locations.Any(l => l.IsInSource);

    // BCL and framework types (dates, Guid, Uri, streams, JsonElement, ProblemDetails, JObject, ...)
    // do not serialize as a plain object of their public properties.
    private static bool IsFrameworkType(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString() ?? "";
        return ns is "System" or "Microsoft" or "Newtonsoft" ||
            ns.StartsWith("System.", StringComparison.Ordinal) ||
            ns.StartsWith("Microsoft.", StringComparison.Ordinal) ||
            ns.StartsWith("Newtonsoft.", StringComparison.Ordinal);
    }

    // [JsonConverter] can write anything; [JsonPolymorphic] / [JsonDerivedType] add a discriminator.
    private static bool HasCustomJsonShape(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var attr in t.GetAttributes())
            {
                if (attr.AttributeClass?.ContainingNamespace?.ToDisplayString() != "System.Text.Json.Serialization")
                    continue;
                if (attr.AttributeClass.Name is "JsonConverterAttribute" or "JsonPolymorphicAttribute" or "JsonDerivedTypeAttribute")
                    return true;
            }
        }
        return false;
    }

    // typeof(T) is emitted into the tool's own assembly: every type involved must be visible there.
    private static bool IsAccessible(ITypeSymbol type, IAssemblySymbol? toolAssembly)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return IsAccessible(array.ElementType, toolAssembly);
            case INamedTypeSymbol named:
                for (INamedTypeSymbol? t = named; t is not null; t = t.ContainingType)
                {
                    var access = t.DeclaredAccessibility;
                    if (access == Accessibility.Public) continue;
                    if (access is Accessibility.Internal or Accessibility.ProtectedOrInternal &&
                        toolAssembly is not null &&
                        SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, toolAssembly))
                        continue;
                    return false;
                }
                return named.TypeArguments.All(a => IsAccessible(a, toolAssembly));
            case ITypeParameterSymbol:
                return false;
            default:
                return type.SpecialType != SpecialType.None;
        }
    }
}
