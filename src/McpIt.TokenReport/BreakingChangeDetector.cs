using System.Text.Json;

namespace McpIt.TokenReport;

/// <summary>A potential client incompatibility at a JSON Pointer relative to the tool.</summary>
public sealed record BreakingChange(string Tool, string Path, string Reason);

/// <summary>Structural checks for common MCP schema changes, not a complete JSON Schema evaluator.</summary>
public static class BreakingChangeDetector
{
    /// <summary>Checks old calls against new inputs and new results against old outputs.</summary>
    public static IReadOnlyList<BreakingChange> Compare(IEnumerable<ToolDescriptor> baseline,
        IEnumerable<ToolDescriptor> current)
    {
        var changes = new List<BreakingChange>();
        var latest = current.ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (var before in baseline.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            if (!latest.TryGetValue(before.Name, out var after))
            {
                changes.Add(new(before.Name, "", "Tool removed"));
                continue;
            }

            Check(before.InputSchemaJson, after.InputSchemaJson, false);
            if (before.OutputSchemaJson is { } previous)
            {
                if (after.OutputSchemaJson is { } next)
                    Check(next, previous, true);
                else
                    changes.Add(new(before.Name, "/outputSchema", "Output schema removed"));
            }

            void Check(string produced, string accepted, bool output)
            {
                if (produced == accepted) return;
                using var source = JsonDocument.Parse(produced);
                using var target = JsonDocument.Parse(accepted);
                Visit(source.RootElement, target.RootElement, output ? "/outputSchema" : "/inputSchema",
                    output, (path, reason) => changes.Add(new(before.Name, path, reason)));
            }
        }
        return changes;
    }

    private static void Visit(JsonElement source, JsonElement target, string path, bool output,
        Action<string, string> report)
    {
        if (source.ValueKind == JsonValueKind.False || target.ValueKind == JsonValueKind.True)
            return;
        if (target.ValueKind == JsonValueKind.False)
        {
            report(path, output ? "Previously forbidden values now possible" : "Values no longer accepted");
            return;
        }

        var allowed = Strings(Get(target, "type")).ToHashSet(StringComparer.Ordinal);
        if (allowed.Contains("number")) allowed.Add("integer");
        var types = Strings(Get(source, "type")).ToArray();
        if (allowed.Count > 0 && (types.Length == 0 || !allowed.IsSupersetOf(types)))
            report(path + "/type", output ? "Output type widened or changed" : "Input type narrowed or changed");

        var choices = Choices(target);
        if (choices is not null && (Choices(source) is not { } values ||
            values.Any(value => !choices.Any(choice => JsonElement.DeepEquals(value, choice)))))
            report(path + (Get(target, "const").ValueKind == JsonValueKind.Undefined ? "/enum" : "/const"),
                output ? "Additional output values possible" : "Input values no longer accepted");

        foreach (var key in new[] { "minimum", "exclusiveMinimum", "minLength", "minItems", "minProperties",
                                    "maximum", "exclusiveMaximum", "maxLength", "maxItems", "maxProperties" })
        {
            var limit = Get(target, key);
            var actual = Get(source, key);
            if (limit.ValueKind != JsonValueKind.Number) continue;
            bool minimum = key.StartsWith("min", StringComparison.Ordinal) || key == "exclusiveMinimum";
            if (actual.ValueKind != JsonValueKind.Number ||
                (minimum ? actual.GetDouble() < limit.GetDouble() : actual.GetDouble() > limit.GetDouble()))
                report(path + "/" + key, output ? "Output bound relaxed" : "Input bound tightened");
        }

        foreach (var key in new[] { "pattern", "format", "multipleOf", "uniqueItems" })
        {
            var restriction = Get(target, key);
            var existing = Get(source, key);
            if (restriction.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False) &&
                (existing.ValueKind == JsonValueKind.Undefined || !JsonElement.DeepEquals(existing, restriction)))
                report(path + "/" + key, output ? "Output constraint changed or removed" : "Input constraint added or changed");
        }

        foreach (var name in Strings(Get(target, "required"))
            .Except(Strings(Get(source, "required")), StringComparer.Ordinal).Order(StringComparer.Ordinal))
            report(path + "/properties/" + Escape(name), output ? "Output no longer required" : "New required input");

        var extra = Get(target, "additionalProperties");
        var supplied = Get(source, "additionalProperties");
        if (extra.ValueKind is JsonValueKind.False or JsonValueKind.Object)
            Visit(supplied, extra, path + "/additionalProperties", output, report);

        var properties = Get(source, "properties");
        var accepted = Get(target, "properties");
        if (properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                var child = path + "/properties/" + Escape(property.Name);
                var expected = Get(accepted, property.Name);
                if (expected.ValueKind != JsonValueKind.Undefined)
                    Visit(property.Value, expected, child, output, report);
                else if (!output)
                    report(child, "Input property removed");
                else if (extra.ValueKind is JsonValueKind.False or JsonValueKind.Object)
                    Visit(property.Value, extra, child, output, report);
            }
        }

        var items = Get(target, "items");
        if (items.ValueKind != JsonValueKind.Undefined)
            Visit(Get(source, "items"), items, path + "/items", output, report);
    }

    private static string Escape(string name) => name.Replace("~", "~0").Replace("/", "~1");

    private static JsonElement Get(JsonElement schema, string key) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty(key, out var value) ? value : default;

    private static IEnumerable<string> Strings(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Array => value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String)
            .Select(v => v.GetString()!),
        _ => []
    };

    private static JsonElement[]? Choices(JsonElement schema)
    {
        var constant = Get(schema, "const");
        if (constant.ValueKind != JsonValueKind.Undefined) return [constant];
        var values = Get(schema, "enum");
        return values.ValueKind == JsonValueKind.Array ? values.EnumerateArray().ToArray() : null;
    }
}
