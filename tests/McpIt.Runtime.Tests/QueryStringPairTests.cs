using McpIt;

namespace McpIt.Runtime.Tests;

// QueryStringBuilder.Pair formats one member of a flattened [FromQuery] object (#15).
public class QueryStringPairTests
{
    [Fact]
    public void Null_is_left_out() => Assert.Null(QueryStringBuilder.Pair("a", null));

    [Fact]
    public void Collections_repeat_the_key_and_skip_null_items()
    {
        Assert.Equal("ids=1&ids=2", QueryStringBuilder.Pair("ids", new[] { 1, 2 }));
        Assert.Equal("t=a%20b&t=c", QueryStringBuilder.Pair("t", new List<string?> { "a b", null, "c" }));
        Assert.Null(QueryStringBuilder.Pair("ids", Array.Empty<int>()));
    }

    [Fact]
    public void Strings_are_not_treated_as_collections() =>
        Assert.Equal("q=x%26y", QueryStringBuilder.Pair("q", "x&y"));

    [Fact]
    public void Values_use_invariant_formats()
    {
        Assert.Equal("b=true", QueryStringBuilder.Pair("b", true));
        Assert.Equal("d=1.5", QueryStringBuilder.Pair("d", 1.5m));
        Assert.Equal("t=2027-05-01T00%3A00%3A00.0000000Z",
            QueryStringBuilder.Pair("t", new DateTime(2027, 5, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("e=Friday", QueryStringBuilder.Pair("e", DayOfWeek.Friday));
    }
}
