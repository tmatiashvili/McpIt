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
        for (var t = controller; t is not null; t = t.BaseType)
            if (t.GetAttributes().Any(IsApiBehaviorAttribute))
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

    private static bool IsUnattributed(IParameterSymbol p) =>
        !p.GetAttributes().Any(a => BindingSourceAttributes.Contains(a.AttributeClass?.ToDisplayString() ?? string.Empty));

    // (#32) A controller without [ApiController] binds an unattributed object's properties from
    // the query string or form, never from the JSON body: such an argument is flattened into
    // query pairs like a [FromQuery] object. Collections are not (MVC wants indexed keys there).
    private static bool IsPlainControllerObject(IParameterSymbol p, string route, EndpointKind kind) =>
        kind == EndpointKind.Controller
        && IsUnattributed(p)
        && RouteTokens.FindParameter(route, p.Name) is null
        && IsComplex(p.Type)
        && !IsCollection(p.Type);

    // Any T[] or IEnumerable<T> other than string.
    private static bool IsCollection(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String) return false;
        if (type is IArrayTypeSymbol) return true;
        if (type is not INamedTypeSymbol named) return false;
        return named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
            || named.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
    }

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
        switch (kind)
        {
            case EndpointKind.ApiController:
                return IsMvcComplex(type) ? (ParameterSource.Body, true) : (ParameterSource.Query, false);

            case EndpointKind.Controller:
                // Simple values and collections of simple values come from the query string. A
                // collection of objects keeps the body as before: MVC binds it only from indexed
                // query/form keys (items[0].Name), which McpIt does not send. Not an inferred body.
                return IsComplex(type) && !IsSimpleCollection(type)
                    ? (ParameterSource.Body, false)
                    : (ParameterSource.Query, false);

            default:
                // RequestDelegateFactory: an array of TryParse-able values (or strings) is a query
                // value when the method does not allow an inferred body (GET, DELETE), else the body.
                if (type is IArrayTypeSymbol array)
                    return IsSimpleScalar(array.ElementType) && IsGetOrDelete(httpMethod)
                        ? (ParameterSource.Query, false)
                        : (ParameterSource.Body, true);
                // Interfaces such as IEnumerable<int> are resolved from DI, not the request; they
                // stay query values as before. Other complex types are the body.
                return IsComplex(type) ? (ParameterSource.Body, true) : (ParameterSource.Query, false);
        }
    }
}
