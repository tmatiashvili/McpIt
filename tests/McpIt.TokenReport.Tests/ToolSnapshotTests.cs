using System.Text.Json;

namespace McpIt.TokenReport.Tests;

public class ToolSnapshotTests
{
    [Fact]
    public void Snapshot_round_trips_sorted_tools_and_both_schemas()
    {
        var tools = ToolListParser.Parse("""
            {"tools":[{"name":"z"},{"name":"A","description":"Example",
            "inputSchema":{"properties":{"z":{},"a":{}}},
            "outputSchema":{"type":"object","required":["z","a"]}}]}
            """);
        var json = ToolSnapshot.Serialize(tools);
        Assert.Contains("\"snapshotVersion\": 1", json);
        Assert.Equal(json, ToolSnapshot.Serialize(tools.Reverse()));
        var parsed = ToolListParser.Parse(json);
        Assert.Equal("A", parsed[0].Name);
        Assert.Equal("Example", parsed[0].Description);
        Assert.Equal("""{"properties":{"a":{},"z":{}}}""", parsed[0].InputSchemaJson);
        Assert.Equal("""{"required":["z","a"],"type":"object"}""", parsed[0].OutputSchemaJson);
        Assert.Null(parsed[1].OutputSchemaJson);
        Assert.Equal(json, ToolSnapshot.Serialize(parsed));
    }

    [Fact]
    public void Canonicalize_sorts_objects_inside_arrays()
    {
        Assert.Equal("""[{"a":1,"z":2},null]""", ToolSnapshot.Canonicalize("""[ { "z":2, "a":1 },null]"""));
    }

    [Theory]
    [InlineData("""{"snapshotVersion":2,"tools":[]}""")]
    [InlineData("""{"snapshotVersion":1,"tools":[{"name":"a"}]}""")]
    [InlineData("""{"tools":[{"name":"a"},{"name":"a"}]}""")]
    [InlineData("""{"tools":[{"name":"a","outputSchema":false}]}""")]
    public void Invalid_inventory_fails(string json) =>
        Assert.Throws<JsonException>(() => ToolListParser.Parse(json));

    [Fact]
    public void Duplicate_names_cannot_be_saved()
    {
        var tool = new ToolDescriptor("a", null, "{}");
        Assert.Throws<JsonException>(() => ToolSnapshot.Serialize([tool, tool]));
    }
}
