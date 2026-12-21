using System;
using System.Collections.Generic;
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

    private static readonly (string Attr, string Verb)[] VerbAttributes =
    [
        ("Microsoft.AspNetCore.Mvc.HttpGetAttribute", "GET"),
        ("Microsoft.AspNetCore.Mvc.HttpPostAttribute", "POST"),
        ("Microsoft.AspNetCore.Mvc.HttpPutAttribute", "PUT"),
        ("Microsoft.AspNetCore.Mvc.HttpDeleteAttribute", "DELETE"),
        ("Microsoft.AspNetCore.Mvc.HttpPatchAttribute", "PATCH")
    ];

    // MVC can pair a parameterless HTTP verb attribute with a separate action [Route].
    // Prefer a template on the verb itself, including an explicitly empty template.
    internal static (string Verb, string Route, bool Ambiguous) GetVerbAndRoute(IMethodSymbol method, string defaultVerb)
    {
        string? verb = null;
        string? verbRoute = null;
        string? actionRoute = null;
        var templates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in method.GetAttributes())
        {
            var name = attribute.AttributeClass?.ToDisplayString();
            var match = VerbAttributes.FirstOrDefault(v => v.Attr == name);
            if (match.Attr is null && name != RouteAttributeFqn) continue;

            var template = attribute.ConstructorArguments.Length > 0
                ? attribute.ConstructorArguments[0].Value as string
                : null;
            if (template is not null) templates.Add(template);
            if (name == RouteAttributeFqn)
                actionRoute ??= template;
            else if (verb is null)
            {
                verb = match.Verb;
                verbRoute = template;
            }
        }
        return (verb ?? defaultVerb, verbRoute ?? actionRoute ?? string.Empty, templates.Count > 1);
    }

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
    /// Joins a controller's <c>[Route]</c> template and an action template the way MVC does: an
    /// action template starting with <c>~/</c> or <c>/</c> is absolute and replaces the controller
    /// prefix (issue #14); otherwise the two are joined with one <c>/</c>.
    /// </summary>
    public static string CombineControllerRoute(string classRoute, string actionRoute)
    {
        if (IsRooted(actionRoute)) return StripRoot(actionRoute).Trim('/');
        return Join(StripRoot(classRoute), actionRoute);
    }

    private static bool IsRooted(string template) =>
        template.StartsWith("~/", StringComparison.Ordinal) || template.StartsWith("/", StringComparison.Ordinal);

    private static string StripRoot(string template) =>
        template.StartsWith("~/", StringComparison.Ordinal) ? template.Substring(1) : template;

    private static string Join(string prefix, string suffix)
    {
        prefix = prefix.Trim('/');
        suffix = suffix.Trim('/');
        if (prefix.Length == 0) return suffix;
        if (suffix.Length == 0) return prefix;
        return prefix + "/" + suffix;
    }

    /// <summary>
    /// The route parameters of a template, in order. Handles every ASP.NET Core parameter form:
    /// constraints (<c>{id:int:min(1)}</c>), optional (<c>{x?}</c>), default (<c>{x=5}</c>) and
    /// catch-all (<c>{*rest}</c> / <c>{**rest}</c>); <c>{{</c> and <c>}}</c> are literal braces.
    /// </summary>
    internal static IReadOnlyList<RouteParameterToken> ParseParameters(string template)
    {
        var result = new List<RouteParameterToken>();
        if (string.IsNullOrEmpty(template)) return result;

        var i = 0;
        while (i < template.Length)
        {
            var c = template[i];
            if ((c == '{' || c == '}') && i + 1 < template.Length && template[i + 1] == c)
            {
                i += 2; // escaped literal brace
                continue;
            }
            if (c != '{')
            {
                i++;
                continue;
            }

            var j = i + 1;
            while (j < template.Length)
            {
                if ((template[j] == '{' || template[j] == '}') && j + 1 < template.Length && template[j + 1] == template[j])
                {
                    j += 2;
                    continue;
                }
                if (template[j] == '}') break;
                j++;
            }
            if (j >= template.Length) break; // unterminated: not a parameter

            var token = ParseToken(template.Substring(i + 1, j - i - 1), i, j - i + 1);
            if (token is not null) result.Add(token.Value);
            i = j + 1;
        }
        return result;
    }

    /// <summary>The route parameter named <paramref name="name"/> (case-insensitive, as MVC matches), if any.</summary>
    internal static RouteParameterToken? FindParameter(string template, string name)
    {
        foreach (var token in ParseParameters(template))
            if (string.Equals(token.Name, name, StringComparison.OrdinalIgnoreCase))
                return token;
        return null;
    }

    /// <summary>Turns a literal template segment into the text MVC matches: <c>{{</c>/<c>}}</c> become single braces.</summary>
    public static string UnescapeLiteral(string text) => text.Replace("{{", "{").Replace("}}", "}");

    private static RouteParameterToken? ParseToken(string content, int start, int length)
    {
        var isCatchAll = false;
        var k = 0;
        while (k < content.Length && content[k] == '*')
        {
            isCatchAll = true;
            k++;
        }

        var nameStart = k;
        while (k < content.Length && content[k] != ':' && content[k] != '=' && content[k] != '?')
            k++;
        var name = content.Substring(nameStart, k - nameStart).Trim();
        if (name.Length == 0) return null;

        // Constraints may hold '=' or '?' inside parentheses (regex(...)); the default value
        // starts at the first '=' outside them.
        string? defaultValue = null;
        var depth = 0;
        for (var m = k; m < content.Length; m++)
        {
            var ch = content[m];
            if (ch == '(') depth++;
            else if (ch == ')' && depth > 0) depth--;
            else if (ch == '=' && depth == 0)
            {
                defaultValue = content.Substring(m + 1);
                break;
            }
        }

        // A '?' inside a regex(...) constraint is always followed by ')', so a trailing '?' is the
        // optional marker.
        var isOptional = content.EndsWith("?", StringComparison.Ordinal);
        if (defaultValue is not null && defaultValue.EndsWith("?", StringComparison.Ordinal))
            defaultValue = defaultValue.Substring(0, defaultValue.Length - 1);

        return new RouteParameterToken(name, start, length, isOptional, defaultValue, isCatchAll);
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

/// <summary>One <c>{...}</c> route parameter in a template (see <see cref="RouteTokens.ParseParameters"/>).</summary>
internal readonly record struct RouteParameterToken(
    string Name,
    int Start,
    int Length,
    bool IsOptional,
    string? DefaultValue,
    bool IsCatchAll)
{
    /// <summary>MVC does not require a value for an optional or defaulted route parameter.</summary>
    public bool CanBeOmitted => IsOptional || DefaultValue is not null;
}
