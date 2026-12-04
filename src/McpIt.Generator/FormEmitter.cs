using System.Linq;
using System.Text;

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
    /// form arguments, or null when it has none.
    /// </summary>
    internal static string? BodyExpression(EndpointModel model)
    {
        if (!HasForm(model)) return null;

        var sb = new StringBuilder("(object?)new global::McpIt.McpFormBody()");
        foreach (var p in model.Parameters.Where(p => p.Source == ParameterSource.Form))
        foreach (var part in p.FormParts)
        {
            var method = part.Kind switch
            {
                FormPartKind.File => "AddFile",
                FormPartKind.Files => "AddFiles",
                _ => "AddField",
            };
            sb.Append('.').Append(method).Append('(').Append(Emitter.Literal(part.Key)).Append(", ")
              .Append(p.Name).Append(part.Access).Append(')');
        }
        return sb.ToString();
    }

    /// <summary>The nested classes mirroring the tool's [FromForm] models ("" when there are none).</summary>
    internal static string ModelClasses(EndpointModel model)
    {
        var sb = new StringBuilder();
        foreach (var p in model.Parameters.Where(p => p.FormModelClass is not null))
        {
            sb.Append("\n\n    /// <summary>Tool argument for the [FromForm] model '").Append(p.Name)
              .Append("', sent as multipart/form-data.</summary>\n")
              .Append("    public sealed class ").Append(p.FormModelClass).Append("\n    {\n");
            foreach (var prop in p.FormModelProperties)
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
        return sb.ToString();
    }
}
