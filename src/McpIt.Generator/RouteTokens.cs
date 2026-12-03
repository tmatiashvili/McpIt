using System;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

/// <summary>
/// Controller-route helpers shared by <see cref="ModelBuilder"/> (loopback path) and
/// <see cref="McpManifestGenerator"/> (manifest route) so both resolve the same URL.
/// </summary>
internal static class RouteTokens
{
    private const string RouteAttributeFqn = "Microsoft.AspNetCore.Mvc.RouteAttribute";
    // Not part of ASP.NET Core itself: Asp.Versioning ships [ControllerName] with a convention
    // that renames the controller. Matched by simple name, like the other versioning attributes.
    private const string ControllerNameAttributeName = "ControllerNameAttribute";
    private const string ActionNameAttributeFqn = "Microsoft.AspNetCore.Mvc.ActionNameAttribute";
    private const string AreaAttributeFqn = "Microsoft.AspNetCore.Mvc.AreaAttribute";

    /// <summary>
    /// Class-level <c>[Route]</c> template. <c>RouteAttribute</c> is inherited, so a route
    /// declared on a base controller (e.g. <c>[Route("api/[controller]")]</c> on an
    /// <c>ApiControllerBase</c>) applies to derived controllers; the nearest declaration wins.
    /// </summary>
    public static string GetClassRoute(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            var routeAttr = t.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == RouteAttributeFqn);
            if (routeAttr is not null)
                return routeAttr.ConstructorArguments.Length > 0
                    ? routeAttr.ConstructorArguments[0].Value as string ?? string.Empty
                    : string.Empty;
        }
        return string.Empty;
    }

    /// <summary>
    /// Replaces the MVC route tokens <c>[controller]</c>, <c>[action]</c> and <c>[area]</c>
    /// (case-insensitive) with the values MVC would use for <paramref name="method"/>, and
    /// unescapes <c>[[</c> / <c>]]</c> to literal brackets. Unknown tokens are left as-is.
    /// </summary>
    public static string Expand(string template, IMethodSymbol method)
    {
        if (string.IsNullOrEmpty(template) || template.IndexOf('[') < 0 && template.IndexOf(']') < 0)
            return template;

        var sb = new StringBuilder(template.Length);
        var i = 0;
        while (i < template.Length)
        {
            var c = template[i];
            if (c == '[' && i + 1 < template.Length && template[i + 1] == '[')
            {
                sb.Append('[');
                i += 2;
                continue;
            }
            if (c == ']' && i + 1 < template.Length && template[i + 1] == ']')
            {
                sb.Append(']');
                i += 2;
                continue;
            }
            if (c == '[')
            {
                var close = template.IndexOf(']', i + 1);
                if (close > i)
                {
                    var token = template.Substring(i + 1, close - i - 1);
                    var value = Resolve(token, method);
                    if (value is not null)
                    {
                        sb.Append(value);
                        i = close + 1;
                        continue;
                    }
                }
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static string? Resolve(string token, IMethodSymbol method)
    {
        if (token.Equals("controller", StringComparison.OrdinalIgnoreCase))
            return ControllerName(method.ContainingType);
        if (token.Equals("action", StringComparison.OrdinalIgnoreCase))
            return ActionName(method);
        if (token.Equals("area", StringComparison.OrdinalIgnoreCase))
            return StringArg(method, AreaAttributeFqn) ?? StringArgInherited(method.ContainingType, AreaAttributeFqn);
        return null;
    }

    // [ControllerName] (Asp.Versioning) wins; otherwise the class name minus a trailing "Controller".
    private static string ControllerName(INamedTypeSymbol type)
    {
        string? explicitName = null;
        for (var t = type; t is not null && explicitName is null; t = t.BaseType)
        {
            var attr = t.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name == ControllerNameAttributeName);
            if (attr is { ConstructorArguments.Length: > 0 })
                explicitName = attr.ConstructorArguments[0].Value as string;
        }
        if (!string.IsNullOrEmpty(explicitName)) return explicitName!;

        const string suffix = "Controller";
        var name = type.Name;
        return name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? name.Substring(0, name.Length - suffix.Length)
            : name;
    }

    // MVC: [ActionName] wins; otherwise the method name with a trailing "Async" removed
    // (MvcOptions.SuppressAsyncSuffixInActionNames defaults to true).
    private static string ActionName(IMethodSymbol method)
    {
        var explicitName = StringArg(method, ActionNameAttributeFqn);
        if (!string.IsNullOrEmpty(explicitName)) return explicitName!;

        const string suffix = "Async";
        var name = method.Name;
        return name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal)
            ? name.Substring(0, name.Length - suffix.Length)
            : name;
    }

    private static string? StringArg(ISymbol symbol, string attributeFqn)
    {
        var attr = symbol.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString() == attributeFqn);
        return attr is { ConstructorArguments.Length: > 0 }
            ? attr.ConstructorArguments[0].Value as string
            : null;
    }

    private static string? StringArgInherited(INamedTypeSymbol type, string attributeFqn)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            var value = StringArg(t, attributeFqn);
            if (value is not null) return value;
        }
        return null;
    }
}
