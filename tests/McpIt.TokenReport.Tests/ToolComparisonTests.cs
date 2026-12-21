namespace McpIt.TokenReport.Tests;

public class ToolComparisonTests
{
    private static readonly FakeWordTokenizer Tokenizer = new();
    private static readonly ToolDescriptor Tool = new("lookup", "Find", "{}");

    [Fact]
    public void Breaking_changes_include_reasons_in_all_formats()
    {
        var report = ToolComparison.Compare([Tool], [], Tokenizer);
        var finding = Assert.Single(report.BreakingChanges);
        Assert.Contains(finding.Reason, report.Render(false));
        Assert.Contains("### Breaking changes", report.Render(true));
        using var document = System.Text.Json.JsonDocument.Parse(report.RenderJson());
        var entry = document.RootElement.GetProperty("breakingChanges")[0];
        Assert.Equal(Tool.Name, entry.GetProperty("tool").GetString());
        Assert.Equal(finding.Reason, entry.GetProperty("reason").GetString());
        Assert.Equal(finding.Path, entry.GetProperty("path").GetString());
    }

    [Fact]
    public void Added_tools_only_trigger_the_strict_schema_gate()
    {
        var report = ToolComparison.Compare([], [Tool], Tokenizer);
        Assert.True(report.HasSchemaChanges);
        Assert.Empty(report.BreakingChanges);
        Assert.DoesNotContain("Breaking changes", report.Render(true));
    }

    [Fact]
    public void Added_and_removed_tools_contribute_signed_costs_in_name_order()
    {
        var report = ToolComparison.Compare([Tool], [new("add", "Add an item", "{}")], Tokenizer);
        Assert.True(report.HasSchemaChanges);
        Assert.Equal(3, report.BaselineTokens);
        Assert.Equal(5, report.CurrentTokens);
        Assert.Equal(2, report.Delta);
        var text = report.Render(true);
        Assert.Contains("net +2", text);
        Assert.Contains("| add | 0 | 5 | +5 | added |", text);
        Assert.Contains("| lookup | 3 | 0 | -3 | removed |", text);
        Assert.True(text.IndexOf("added", StringComparison.Ordinal) < text.IndexOf("removed", StringComparison.Ordinal));
    }

    [Fact]
    public void Description_changes_alone_do_not_fail_the_schema_gate()
    {
        var report = ToolComparison.Compare([Tool], [Tool with { Description = null }], Tokenizer);
        Assert.False(report.HasSchemaChanges);
        Assert.Equal(-1, report.Delta);
        Assert.Contains("description", report.Render(false));
    }

    [Fact]
    public void Schema_paths_are_visible_even_with_zero_delta()
    {
        var before = Tool with { InputSchemaJson = """{"properties":{"a/b":{"type":"string"}}}""" };
        var after = Tool with
        {
            InputSchemaJson = """{"properties":{"a/b":{"type":"number"}}}""",
            Description = "Search",
            OutputSchemaJson = """{"description":"not part of listing cost"}"""
        };
        var report = ToolComparison.Compare([before], [after], Tokenizer);
        Assert.Equal(0, report.Delta);
        Assert.True(report.HasSchemaChanges);
        Assert.Contains("input schema /properties/a~1b/type, output schema added, description", report.Render(false));
    }

    [Fact]
    public void Output_only_change_triggers_schema_gate()
    {
        var before = Tool with { OutputSchemaJson = """{"type":"string"}""" };
        var after = Tool with { OutputSchemaJson = """{"type":"integer"}""" };
        var report = ToolComparison.Compare([before], [after], Tokenizer);
        Assert.True(report.HasSchemaChanges);
        Assert.Equal(0, report.Delta);
        Assert.Contains("output schema /type", report.Render(false));
    }

    [Fact]
    public void Formatting_and_property_order_are_ignored_for_both_cost_and_schema()
    {
        var before = Tool with { InputSchemaJson = """{ "b": 2, "a": 1 }""" };
        var after = Tool with { InputSchemaJson = """{"a":1,"b":2}""" };
        var report = ToolComparison.Compare([before], [after], Tokenizer);
        Assert.False(report.HasSchemaChanges);
        Assert.Equal(0, report.Delta);
        Assert.Contains("No tool changes", report.Render(false));
    }

    [Fact]
    public void Markdown_keeps_untrusted_tool_names_in_one_cell()
    {
        var report = ToolComparison.Compare([], [Tool with { Name = "x|y\n<script>`" }], Tokenizer);
        Assert.Contains("x&#124;y &#60;script&#62;&#96;", report.Render(true));
    }
}
