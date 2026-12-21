using System.Collections.Generic;
using System.Linq;
using System.Text;
using McpIt.Generator.Internal;

namespace McpIt.Generator;

/// <summary>
/// Emission for form arguments (#23): the McpFormBody the tool sends instead of a JSON body, and
/// the classes that mirror [FromForm] models in the tool's input schema.
/// </summary>
internal static class FormEmitter
{
    internal static bool HasForm(EndpointModel model) =>
        model.Parameters.Any(p => p.Source == ParameterSource.Form);

    /// <summary>
    /// <c>(object?)new global::McpIt.McpFormBody().AddField(...).AddFile(...)</c> for a tool with
    /// form arguments, or null when it has none. A collection of objects (#30) becomes
    /// <c>.AddItems("Items", x?.Items, static (b, k, i) => b.AddField(k + ".Name", i.Name))</c>,
    /// which adds each item's parts under <c>Items[0]</c>, <c>Items[1]</c>, ...
    /// </summary>
    internal static string? BodyExpression(EndpointModel model)
    {
        if (!HasForm(model)) return null;

        var sb = new StringBuilder("(object?)new global::McpIt.McpFormBody()");
        foreach (var p in model.Parameters.Where(p => p.Source == ParameterSource.Form))
            AppendParts(sb, p.FormParts, ParameterClassifier.Identifier(p.Name), keyVariable: null, level: 1);
        return sb.ToString();
    }

    // At the top level keys are literals; inside an item lambda they are appended to its indexed
    // name variable and accesses start from its item variable.
    private static void AppendParts(StringBuilder sb, IEnumerable<FormPart> parts, string target, string? keyVariable, int level)
    {
        foreach (var part in parts)
        {
            var key = keyVariable is null ? Emitter.Literal(part.Key) : keyVariable + " + " + Emitter.Literal(part.Key);
            if (part.Kind == FormPartKind.Items)
            {
                var (b, k, i) = ("__mcpBody" + level, "__mcpKey" + level, "__mcpItem" + level);
                sb.Append(".AddItems(").Append(key).Append(", ").Append(target).Append(part.Access)
                  .Append(", static (").Append(b).Append(", ").Append(k).Append(", ").Append(i).Append(") => ").Append(b);
                AppendParts(sb, part.ItemParts, i, k, level + 1);
                sb.Append(')');
                continue;
            }

            var method = part.Kind switch
            {
                FormPartKind.File => "AddFile",
                FormPartKind.Files => "AddFiles",
                _ => "AddField",
            };
            sb.Append('.').Append(method).Append('(').Append(key).Append(", ")
              .Append(target).Append(part.Access).Append(')');
        }
    }

    /// <summary>The nested classes mirroring the tool's [FromForm] models and query objects ("" when there are none).</summary>
    internal static string ModelClasses(EndpointModel model)
    {
        var sb = new StringBuilder();
        foreach (var p in model.Parameters.Where(p => p.FormModelClass is not null))
        {
            // (#33) A query object mirrored because members are parsed from one string.
            var query = p.Source == ParameterSource.Query;
            AppendClass(sb, p.FormModelClass!, p.FormModelProperties, query
                ? "Tool argument for the query object '" + p.Name + "', sent as query-string pairs."
                : "Tool argument for the [FromForm] model '" + p.Name + "', sent as multipart/form-data.");
            foreach (var nested in p.FormNestedClasses)
                AppendClass(sb, nested.Name, nested.Properties, query
                    ? "Part of the query object '" + p.Name + "'."
                    : "Part of the [FromForm] model '" + p.Name + "' that holds files or values parsed from one string.");
        }
        return sb.ToString();
    }

    private static void AppendClass(StringBuilder sb, string name, EquatableArray<FormModelProperty> properties, string summary)
    {
        sb.Append("\n\n    /// <summary>").Append(summary).Append("</summary>\n")
          .Append("    public sealed class ").Append(name).Append("\n    {\n");
        foreach (var prop in properties)
        {
            sb.Append("        ");
            var annotations = Emitter.Annotations(prop.Description, prop.Constraints);
            if (annotations.Length > 0) sb.Append(annotations).Append(' ');
            if (prop.Required) sb.Append("[global::System.Text.Json.Serialization.JsonRequired] ");
            sb.Append("public ").Append(prop.TypeFullyQualified).Append(' ').Append(prop.Name).Append(" { get; set; }");
            // A required reference-type member has no default; keep #nullable enable quiet.
            if (prop.Required && !prop.TypeFullyQualified.EndsWith("?", System.StringComparison.Ordinal))
                sb.Append(" = default!;");
            sb.Append('\n');
        }
        sb.Append("    }");
    }
}
