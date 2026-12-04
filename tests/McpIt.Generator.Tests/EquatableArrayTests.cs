using McpIt.Generator.Internal;

namespace McpIt.Generator.Tests;

public class EquatableArrayTests
{
    [Fact]
    public void Equal_arrays_with_same_contents_are_equal()
    {
        var a = new EquatableArray<string>(new[] { "x", "y" });
        var b = new EquatableArray<string>(new[] { "x", "y" });
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Arrays_with_different_contents_are_not_equal()
    {
        var a = new EquatableArray<string>(new[] { "x" });
        var b = new EquatableArray<string>(new[] { "y" });
        Assert.NotEqual(a, b);
    }

    // (#30) Form parts nest (a collection's item parts) and mirror classes hold properties; both must
    // compare by value so the incremental pipeline caches the endpoint model.
    [Fact]
    public void Nested_form_parts_and_mirror_classes_compare_by_value()
    {
        static FormPart Items() => new(FormPartKind.Items, "Items", "?.Items",
            new EquatableArray<FormPart>(new[] { new FormPart(FormPartKind.File, ".File", ".File") }));
        static FormMirrorClass Mirror() => new("RequestFormItemsItem", new EquatableArray<FormModelProperty>(new[]
            { new FormModelProperty("File", "global::McpIt.McpFileArgument?", null, null, false) }));

        Assert.Equal(Items(), Items());
        Assert.Equal(Items().GetHashCode(), Items().GetHashCode());
        Assert.Equal(Mirror(), Mirror());
        Assert.NotEqual(Items(), Items() with { ItemParts = default });
    }
}
