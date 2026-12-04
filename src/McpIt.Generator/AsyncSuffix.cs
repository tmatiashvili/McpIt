using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

/// <summary>
/// Async-suffix handling for derived tool names and titles (issue #8), shared by
/// <see cref="ModelBuilder"/> and <see cref="McpManifestGenerator"/> so the manifest agrees with
/// the emitted tool names.
///
/// A trailing "Async" is dropped from the method name a tool name or title is derived from, but
/// only when the method returns Task, Task&lt;T&gt;, ValueTask or ValueTask&lt;T&gt; (mirrors MVC's
/// SuppressAsyncSuffixInActionNames). An explicit Name/Title is never touched. When the stripped
/// name collides with another tool's name, the suffix is kept for the stripped tool(s).
/// </summary>
internal static class AsyncSuffix
{
    private const string Suffix = "Async";

    /// <summary>
    /// The method name with a trailing "Async" removed when the method returns a task type;
    /// null when nothing is stripped.
    /// </summary>
    public static string? StrippedName(IMethodSymbol method)
    {
        var name = method.Name;
        if (name.Length <= Suffix.Length || !name.EndsWith(Suffix, StringComparison.Ordinal))
            return null;
        return IsTaskType(method.ReturnType) ? name.Substring(0, name.Length - Suffix.Length) : null;
    }

    private static bool IsTaskType(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named) return false;
        if (named.Name is not ("Task" or "ValueTask")) return false;
        if (named.Arity > 1) return false;
        return named.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks";
    }

    /// <summary>
    /// True when a tool whose derived name dropped "Async" (<paramref name="unstripped"/> non-null)
    /// must keep the suffix because its stripped <paramref name="name"/> equals another tool's name.
    /// Tools sharing the same unstripped name are not counted against each other (they already
    /// collided before stripping, and keeping the suffix would not separate them); this also
    /// excludes the tool itself from <paramref name="allTools"/>.
    /// </summary>
    public static bool KeepsSuffix(string name, string? unstripped, IEnumerable<ToolNameEntry> allTools) =>
        unstripped is not null
        && allTools.Any(t => t.Name == name && (t.Unstripped ?? t.Name) != unstripped);
}

/// <summary>A tool's (possibly Async-stripped) name and its unstripped fallback, if any.</summary>
public readonly record struct ToolNameEntry(string Name, string? Unstripped);
