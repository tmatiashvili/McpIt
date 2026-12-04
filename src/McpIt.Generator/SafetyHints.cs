using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

/// <summary>
/// The safety-hint arguments of one <c>[McpTool]</c> attribute (#36). A null value means the
/// property was not set on that attribute.
/// </summary>
internal readonly record struct SafetyArgs(
    bool? ReadOnly, bool? Destructive, bool? Idempotent, bool? OpenWorld, bool AllowDestructive)
{
    public static readonly SafetyArgs None = default;
}

/// <summary>
/// Resolves the MCP tool annotations (readOnly, destructive, idempotent, openWorld) from the HTTP
/// verb and the explicit <c>[McpTool]</c> overrides on the controller class and the action (#36).
/// </summary>
internal static class SafetyHints
{
    public static (bool ReadOnly, bool Destructive, bool Idempotent) FromVerb(string verb) => verb switch
    {
        "GET" => (true, false, true),
        "HEAD" => (true, false, true),
        "POST" => (false, true, false),
        "PUT" => (false, true, true),
        "PATCH" => (false, true, false),
        "DELETE" => (false, true, true),
        _ => (false, false, false),
    };

    public static SafetyArgs Read(AttributeData? attr)
    {
        if (attr is null) return SafetyArgs.None;
        bool? readOnly = null, destructive = null, idempotent = null, openWorld = null;
        var allowDestructive = false;
        foreach (var kv in attr.NamedArguments)
        {
            // Value throws on an array constant (Keywords), so check the kind first.
            if (kv.Value.Kind == TypedConstantKind.Array || kv.Value.Value is not bool b) continue;
            switch (kv.Key)
            {
                case "ReadOnly": readOnly = b; break;
                case "Destructive": destructive = b; break;
                case "Idempotent": idempotent = b; break;
                case "OpenWorld": openWorld = b; break;
                case "AllowDestructive": allowDestructive = b; break;
            }
        }
        return new SafetyArgs(readOnly, destructive, idempotent, openWorld, allowDestructive);
    }

    /// <summary>
    /// Final hints. Each property resolves on its own: the action value wins over the class value.
    /// Then, starting from the verb values:
    /// <list type="number">
    /// <item>ReadOnly = true sets readOnly, clears destructive and sets idempotent; ReadOnly = false
    /// clears readOnly only.</item>
    /// <item>Destructive sets destructive; Destructive = true also clears readOnly. When ReadOnly = true
    /// and Destructive = true come from different attributes, the action's wins; on the same attribute
    /// (MCPGEN009) Destructive wins.</item>
    /// <item>Idempotent, when set at either level, wins over the value ReadOnly implies.</item>
    /// <item>OpenWorld defaults to false.</item>
    /// </list>
    /// </summary>
    public static (bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld) Resolve(
        string verb, SafetyArgs classArgs, SafetyArgs actionArgs)
    {
        var (readOnly, destructive, idempotent) = FromVerb(verb);
        var verbIdempotent = idempotent;

        var ro = actionArgs.ReadOnly ?? classArgs.ReadOnly;
        var roOnAction = actionArgs.ReadOnly.HasValue;
        var de = actionArgs.Destructive ?? classArgs.Destructive;
        var deOnAction = actionArgs.Destructive.HasValue;

        if (ro is bool r)
        {
            readOnly = r;
            if (r)
            {
                destructive = false;
                idempotent = true;
            }
        }

        if (de is bool d)
        {
            // An action-level ReadOnly = true beats a class-level Destructive = true.
            var readOnlyWins = d && ro == true && roOnAction && !deOnAction;
            if (!readOnlyWins)
            {
                destructive = d;
                if (d)
                {
                    // A write after all: drop the idempotent value ReadOnly implied (a class
                    // ReadOnly = true must not make a POST/PATCH write look safe to retry).
                    if (readOnly) idempotent = verbIdempotent;
                    readOnly = false;
                }
            }
        }

        if ((actionArgs.Idempotent ?? classArgs.Idempotent) is bool i)
            idempotent = i;

        var openWorld = actionArgs.OpenWorld ?? classArgs.OpenWorld ?? false;
        return (readOnly, destructive, idempotent, openWorld);
    }

    /// <summary>
    /// The MCPGEN009 detail when one attribute combines ReadOnly = true with AllowDestructive = true or
    /// Destructive = true; null when neither attribute does. A class AllowDestructive with an action
    /// ReadOnly is not a conflict.
    /// </summary>
    public static string? Conflict(SafetyArgs classArgs, SafetyArgs actionArgs)
    {
        var parts = new List<string>(2);
        AddConflict(parts, actionArgs, "[McpTool]");
        AddConflict(parts, classArgs, "the controller class's [McpTool]");
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static void AddConflict(List<string> parts, SafetyArgs args, string where)
    {
        if (args.ReadOnly != true) return;
        string? with =
            args.AllowDestructive && args.Destructive == true ? "AllowDestructive = true and Destructive = true"
            : args.AllowDestructive ? "AllowDestructive = true"
            : args.Destructive == true ? "Destructive = true"
            : null;
        if (with is not null)
            parts.Add($"ReadOnly = true is combined with {with} on {where}; remove one of them");
    }
}
