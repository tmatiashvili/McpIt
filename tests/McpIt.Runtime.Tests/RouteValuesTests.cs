using McpIt;
using ModelContextProtocol;

namespace McpIt.Runtime.Tests;

// Route values a generated tool puts in the loopback path must never leave the tool's own route:
// HttpClient normalizes "." / ".." segments, so they are refused.
public class RouteValuesTests
{
    [Theory]
    [InlineData("../x")]
    [InlineData("a/../../b")]
    [InlineData("./a")]
    [InlineData("a/.")]
    [InlineData("..")]
    [InlineData("..%2Fx")]
    [InlineData("%2e%2e/x")]
    [InlineData("%2E%2E/x")]
    [InlineData("a%5c..%5cb")]
    [InlineData("a\\..\\b")]
    [InlineData("a\\b")]
    public void CatchAll_rejects_traversal(string value)
    {
        var ex = Assert.Throws<McpException>(() => RouteValues.CatchAll("path", value));
        Assert.Contains("'path'", ex.Message);
    }

    [Theory]
    [InlineData("a/b/c.txt", "a/b/c.txt")]
    [InlineData("docs/read me.txt", "docs/read%20me.txt")]
    [InlineData("a/b?c#d", "a/b%3Fc%23d")]
    [InlineData("..a/b..", "..a/b..")]
    [InlineData("", "")]
    public void CatchAll_escapes_each_segment_and_keeps_separators(string value, string expected)
    {
        Assert.Equal(expected, RouteValues.CatchAll("path", value));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    public void Segment_rejects_dot_segments(string value)
    {
        Assert.Throws<McpException>(() => RouteValues.Segment("id", value));
    }

    [Theory]
    [InlineData("a/b", "a%2Fb")]
    [InlineData("../admin", "..%2Fadmin")]
    [InlineData("%2e%2e", "%252e%252e")]
    [InlineData("a\\b", "a%5Cb")]
    [InlineData("x y", "x%20y")]
    public void Segment_escapes_the_whole_value_into_one_segment(string value, string expected)
    {
        Assert.Equal(expected, RouteValues.Segment("id", value));
    }

    [Theory]
    [InlineData("files/..")]
    [InlineData("files/.")]
    [InlineData("files/./x")]
    [InlineData("../files")]
    [InlineData("files/%2e%2E")]
    [InlineData("files/%2E/x")]
    public void Path_rejects_composed_dot_segments(string path)
    {
        Assert.Throws<McpException>(() => RouteValues.Path(path));
    }

    [Theory]
    [InlineData("files/report.pdf")]
    [InlineData("files/..a/b..")]
    [InlineData("files/%252e%252e")]
    [InlineData("api/pages/")]
    [InlineData("")]
    public void Path_accepts_ordinary_paths(string path)
    {
        Assert.Equal(path, RouteValues.Path(path));
    }

    [Fact]
    public void Values_are_formatted_with_the_invariant_culture()
    {
        Assert.Equal("1.5", RouteValues.Segment("x", 1.5m));
        Assert.Equal("", RouteValues.Segment("x", null));
    }
}
