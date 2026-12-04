using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

/// <summary>
/// How the endpoint binds a parameter that carries no binding attribute (#32). Each kind of
/// endpoint has its own rule, so the generator must know which one it is generating for.
/// </summary>
public enum EndpointKind
{
    /// <summary>
    /// A controller with [ApiController] (on the class, a base class or the assembly): binding
    /// source inference. A type MVC cannot convert from one string (arrays, List&lt;T&gt;,
    /// IEnumerable&lt;T&gt;, objects) is [FromBody] on every HTTP method; other values are query values.
    /// </summary>
    ApiController,

    /// <summary>
    /// A controller without [ApiController]: no inference. Value providers (route, query, form)
    /// bind simple values, collections of simple values and the properties of complex objects;
    /// the JSON body is never read.
    /// </summary>
    Controller,

    /// <summary>
    /// A minimal-API handler (method group or lambda): RequestDelegateFactory rules. An array of
    /// simple values is a query value on GET/DELETE and the JSON body on POST/PUT/PATCH; any other
    /// complex type (List&lt;T&gt;, objects) is the JSON body (and fails at startup on GET/DELETE).
    /// </summary>
    MinimalApi,
}

// ---------------------------------------------------------------------------
// Where an unattributed parameter goes, per endpoint kind (#32). Checked against real MVC and
// minimal-API binding on .NET 8 and .NET 10 (tests/McpIt.IntegrationTests/CollectionBindingTests).
// ---------------------------------------------------------------------------
public static partial class ParameterClassifier
{
    private const string ApiControllerAttributeFqn = "Microsoft.AspNetCore.Mvc.ApiControllerAttribute";
    private const string ApiBehaviorMetadataFqn = "Microsoft.AspNetCore.Mvc.Infrastructure.IApiBehaviorMetadata";

    // Attributes that choose where a parameter binds; a parameter with none of them is subject
    // to the endpoint kind's inference.
    private static readonly HashSet<string> BindingSourceAttributes = new()
    {
        FromQueryAttributeFqn, FromBodyAttributeFqn, FromRouteAttributeFqn, FromFormAttributeFqn,
        AsParametersAttributeFqn, "Microsoft.AspNetCore.Mvc.FromHeaderAttribute",
        "Microsoft.AspNetCore.Mvc.FromServicesAttribute", "Microsoft.AspNetCore.Http.FromKeyedServicesAttribute",
        "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute",
        "Microsoft.AspNetCore.Mvc.ModelBinderAttribute",
    };

    /// <summary>
    /// The kind of a controller: <see cref="EndpointKind.ApiController"/> when the class, one of its
    /// base classes or its assembly carries [ApiController] (or another IApiBehaviorMetadata
    /// attribute, as MVC checks), <see cref="EndpointKind.Controller"/> otherwise.
    /// </summary>
    public static EndpointKind ControllerKind(INamedTypeSymbol controller)
    {
        // On a base class only attributes MVC inherits count ([AttributeUsage(Inherited = false)]
        // ones do not reach the controller through reflection).
        for (var t = controller; t is not null; t = t.BaseType)
            if (t.GetAttributes().Any(a => IsApiBehaviorAttribute(a) &&
                    (SymbolEqualityComparer.Default.Equals(t, controller) || IsInherited(a))))
                return EndpointKind.ApiController;
        return controller.ContainingAssembly?.GetAttributes().Any(IsApiBehaviorAttribute) == true
            ? EndpointKind.ApiController
            : EndpointKind.Controller;
    }

    // True for a class deriving from ControllerBase (Controller included).
    internal static bool DerivesFromControllerBase(INamedTypeSymbol type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
            if (t.ToDisplayString() == "Microsoft.AspNetCore.Mvc.ControllerBase") return true;
        return false;
    }

    private static bool IsApiBehaviorAttribute(AttributeData attribute)
    {
        if (attribute.AttributeClass is not { } cls) return false;
        for (var t = cls; t is not null; t = t.BaseType)
            if (t.ToDisplayString() == ApiControllerAttributeFqn) return true;
        return cls.AllInterfaces.Any(i => i.ToDisplayString() == ApiBehaviorMetadataFqn);
    }

    // AttributeUsage(Inherited) of an attribute's class, looked up its base classes; true by default.
    private static bool IsInherited(AttributeData attribute)
    {
        for (var t = attribute.AttributeClass; t is not null; t = t.BaseType)
        {
            var usage = t.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "System.AttributeUsageAttribute");
            if (usage is null) continue;
            var inherited = usage.NamedArguments.FirstOrDefault(kv => kv.Key == "Inherited").Value;
            return inherited.Value is not bool b || b;
        }
        return true;
    }

    private static bool IsUnattributed(IParameterSymbol p) =>
        !p.GetAttributes().Any(a => BindingSourceAttributes.Contains(a.AttributeClass?.ToDisplayString() ?? string.Empty));

    // ---------------------------------------------------------------------------
    // Parameters the endpoint gets from DI or the HTTP context (#32 review). They are not tool
    // arguments and nothing is sent for them: a service instance must never be serialized into a
    // request. The MCP SDK would fill such a generated parameter from DI and the loopback call
    // would carry it (1.8.0 sent its type name as a query value).
    // ---------------------------------------------------------------------------

    private static readonly HashSet<string> ServiceAttributes = new()
    {
        "Microsoft.AspNetCore.Mvc.FromServicesAttribute", "Microsoft.AspNetCore.Http.FromKeyedServicesAttribute",
        "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute",
    };

    // Bound from the HTTP context by MVC and minimal APIs alike (special binding sources).
    private static readonly HashSet<string> ContextTypes = new()
    {
        "Microsoft.AspNetCore.Http.HttpContext", "Microsoft.AspNetCore.Http.HttpRequest",
        "Microsoft.AspNetCore.Http.HttpResponse", "System.Security.Claims.ClaimsPrincipal",
        "System.IO.Stream", "System.IO.Pipelines.PipeReader", "System.Threading.CancellationToken",
        "Microsoft.AspNetCore.Http.IFormCollection",
    };

    /// <summary>
    /// True for a parameter the endpoint gets from DI or the HTTP context rather than from the
    /// request data McpIt sends: [FromServices] / [FromKeyedServices], HttpContext, HttpRequest,
    /// HttpResponse, ClaimsPrincipal, Stream, PipeReader, CancellationToken, IFormCollection, an
    /// unattributed interface that is not a collection (IOptions&lt;T&gt;, ILogger&lt;T&gt;,
    /// IServiceProvider, application services, ...) and, on minimal APIs, IEnumerable&lt;T&gt;
    /// (DI reports every IEnumerable&lt;T&gt; as a service). Such parameters are left out of the tool.
    /// </summary>
    public static bool IsBoundOutsideRequest(IParameterSymbol p, EndpointKind kind)
    {
        if (p.GetAttributes().Any(a => ServiceAttributes.Contains(a.AttributeClass?.ToDisplayString() ?? string.Empty)))
            return true;
        if (!IsUnattributed(p)) return false;

        var type = UnwrapNullable(p.Type);
        if (ContextTypes.Contains(FullName(type) ?? string.Empty)) return true;
        if (FileKind(type) is not null) return false;
        if (type.TypeKind != TypeKind.Interface) return false;
        if (!IsCollection(type)) return true;
        return kind == EndpointKind.MinimalApi && type is INamedTypeSymbol named &&
            named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T;
    }

    // ---------------------------------------------------------------------------
    // Types bound from one string. MVC: a TypeConverter from string or (since .NET 7) a static
    // TryParse; minimal APIs: a static TryParse. Checked over Kestrel on .NET 8 and 10.
    // ---------------------------------------------------------------------------

    private const string TypeConverterAttributeFqn = "System.ComponentModel.TypeConverterAttribute";
    private const string StringValuesFqn = "Microsoft.Extensions.Primitives.StringValues";

    private static bool IsParseable(ITypeSymbol type, EndpointKind kind)
    {
        type = UnwrapNullable(type);
        if (IsSimpleScalar(type)) return true;
        if (type is not INamedTypeSymbol named || IsCollection(type) || named.TypeKind == TypeKind.Interface) return false;
        if (HasTryParse(named)) return true;
        return kind != EndpointKind.MinimalApi && HasTypeConverter(named);
    }

    // T[] or IEnumerable<T> of a parseable T (StringValues included).
    private static bool IsParseableCollection(ITypeSymbol type, EndpointKind kind) =>
        IsSimpleCollection(type) || (ElementType(type) is { } element && IsParseable(element, kind));

    private static ITypeSymbol? ElementType(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String) return null;
        if (type is IArrayTypeSymbol array) return array.ElementType;
        if (type is not INamedTypeSymbol named) return null;
        var enumerable = named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
            ? named
            : named.AllInterfaces.FirstOrDefault(i =>
                i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        return enumerable?.TypeArguments[0];
    }

    private static bool HasTryParse(INamedTypeSymbol type) =>
        type.GetMembers("TryParse").OfType<IMethodSymbol>().Any(m =>
            m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
            m.ReturnType.SpecialType == SpecialType.System_Boolean &&
            m.Parameters.Length is 2 or 3 &&
            m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
            m.Parameters[m.Parameters.Length - 1].RefKind == RefKind.Out);

    private static bool HasTypeConverter(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.BaseType)
            if (t.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == TypeConverterAttributeFqn))
                return true;
        return false;
    }

    private static bool IsStringValues(ITypeSymbol type) => FullName(UnwrapNullable(type)) == StringValuesFqn;

    // (#32) A controller without [ApiController] binds an unattributed object's properties from
    // the query string or form, never from the JSON body: such an argument is flattened into
    // query pairs like a [FromQuery] object. Collections are not (MVC wants indexed keys there).
    private static bool IsPlainControllerObject(IParameterSymbol p, string route, EndpointKind kind) =>
        kind == EndpointKind.Controller
        && IsUnattributed(p)
        && RouteTokens.FindParameter(route, p.Name) is null
        && IsComplex(p.Type)
        && !IsCollection(p.Type)
        && !IsParseable(p.Type, kind);

    // Any T[] or IEnumerable<T> other than string.
    private static bool IsCollection(ITypeSymbol type) => ElementType(type) is not null;

    // MVC's ModelMetadata.IsComplexType: no TypeConverter from string. Arrays and interfaces have
    // none, so int[], IEnumerable<int> and List<int> are complex, as are classes and structs other
    // than the framework value types in SimpleFrameworkTypes.
    private static bool IsMvcComplex(ITypeSymbol type) =>
        IsComplex(type) || type is IArrayTypeSymbol || type.TypeKind == TypeKind.Interface;

    private static bool IsGetOrDelete(string httpMethod) =>
        httpMethod is "GET" or "DELETE";

    /// <summary>
    /// The source of an unattributed, non-route parameter under the endpoint kind's inference,
    /// and whether it is an inferred JSON body.
    /// </summary>
    private static (ParameterSource Source, bool InferredBody) InferSource(
        ITypeSymbol type, EndpointKind kind, string httpMethod)
    {
        // One string (TryParse / TypeConverter types) and StringValues: query values for every
        // kind. (No endpoint kind binds StringValues from a JSON body.)
        if (IsParseable(type, kind) || IsStringValues(type)) return (ParameterSource.Query, false);

        switch (kind)
        {
            case EndpointKind.ApiController:
                return IsMvcComplex(type) ? (ParameterSource.Body, true) : (ParameterSource.Query, false);

            case EndpointKind.Controller:
                // Simple values and collections of them come from the query string. A collection
                // of objects keeps the body as before: MVC binds it only from indexed query/form
                // keys (items[0].Name), which McpIt does not send. Not an inferred body.
                return IsComplex(type) && !IsParseableCollection(type, kind)
                    ? (ParameterSource.Body, false)
                    : (ParameterSource.Query, false);

            default:
                // RequestDelegateFactory: an array of TryParse-able values (or strings) is a query
                // value when the method does not allow an inferred body (GET, DELETE), else the body.
                if (type is IArrayTypeSymbol array)
                    return IsParseable(array.ElementType, kind) && IsGetOrDelete(httpMethod)
                        ? (ParameterSource.Query, false)
                        : (ParameterSource.Body, true);
                return IsComplex(type) || type.TypeKind == TypeKind.Interface
                    ? (ParameterSource.Body, true)
                    : (ParameterSource.Query, false);
        }
    }
}
