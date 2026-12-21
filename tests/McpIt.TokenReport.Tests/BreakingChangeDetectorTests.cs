namespace McpIt.TokenReport.Tests;

public class BreakingChangeDetectorTests
{
    private static ToolDescriptor Input(string schema) => new("run", null, schema);
    private static ToolDescriptor Output(string schema) => Input("{}") with { OutputSchemaJson = schema };

    [Fact]
    public void Only_removed_tools_break_and_results_are_ordered()
    {
        var tool = Input("{}");
        var changes = BreakingChangeDetector.Compare(
            [tool, tool with { Name = "z" }, tool with { Name = "a" }],
            [tool with { Description = "Updated" }, tool with { Name = "new" }]);
        Assert.Equal(new[] { "a", "z" }, changes.Select(c => c.Tool));
    }

    [Theory]
    [InlineData("""{"type":["null","string"]}""", """{"type":"string"}""", "/type")]
    [InlineData("""{"type":"number"}""", """{"type":"integer"}""", "/type")]
    [InlineData("""{"enum":[1,2]}""", """{"enum":[2]}""", "/enum")]
    [InlineData("{}", """{"const":null}""", "/const")]
    [InlineData("""{"minimum":0}""", """{"minimum":1}""", "/minimum")]
    [InlineData("{}", """{"maxLength":6}""", "/maxLength")]
    [InlineData("{}", """{"additionalProperties":false}""", "/additionalProperties")]
    [InlineData("""{"properties":{"id":{}}}""", """{"required":["id"],"properties":{"id":{}}}""", "/properties/id")]
    [InlineData("""{"items":{"properties":{"x/~":{"type":["string","boolean"]}}}}""",
                """{"items":{"properties":{"x/~":{"type":"boolean"}}}}""", "/items/properties/x~1~0/type")]
    public void Inputs_and_outputs_have_opposite_compatibility_directions(string wide, string narrow, string path)
    {
        Assert.Equal("/inputSchema" + path,
            Assert.Single(BreakingChangeDetector.Compare([Input(wide)], [Input(narrow)])).Path);
        Assert.Equal("/outputSchema" + path,
            Assert.Single(BreakingChangeDetector.Compare([Output(narrow)], [Output(wide)])).Path);
        Assert.Empty(BreakingChangeDetector.Compare([Input(narrow)], [Input(wide)]));
        Assert.Empty(BreakingChangeDetector.Compare([Output(wide)], [Output(narrow)]));
    }

    [Fact]
    public void Optional_parameters_can_be_added_but_removal_breaks_existing_callers()
    {
        var original = Input("{}");
        var extended = Input("""{"properties":{"x":{"type":"string"}}}""");
        Assert.Empty(BreakingChangeDetector.Compare([original], [extended]));
        Assert.Equal("/inputSchema/properties/x",
            Assert.Single(BreakingChangeDetector.Compare([extended], [original])).Path);
    }

    [Fact]
    public void Output_schema_is_a_guarantee()
    {
        Assert.Empty(BreakingChangeDetector.Compare([Input("{}")], [Output("{}")]));
        Assert.Equal("/outputSchema",
            Assert.Single(BreakingChangeDetector.Compare([Output("{}")], [Input("{}")])).Path);
    }

    [Fact]
    public void Order_and_documentation_do_not_change_constraints()
    {
        var a = Input("""{"required":["id","x"],"enum":[1,2],"description":"old"}""");
        var b = Input("""{"enum":[2,1],"required":["x","id"],"description":"new"}""");
        Assert.Empty(BreakingChangeDetector.Compare([a], [b]));
    }
}
