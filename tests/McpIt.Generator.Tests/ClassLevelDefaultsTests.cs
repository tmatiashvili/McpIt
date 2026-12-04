namespace McpIt.Generator.Tests;

public class ClassLevelDefaultsTests
{
    [Fact]
    public void Class_level_NamePrefix_is_prepended_to_derived_tool_name()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("orders")]
            [McpTool(NamePrefix = "orders_")]
            public class OrdersController : ControllerBase
            {
                /// <summary>x</summary>
                [HttpGet("{id}")]
                [McpTool]
                public string GetOrder(int id) => "ok";
            }
            """;
        var result = GeneratorTestHarness.Run(src);
        Assert.Contains("\"orders_getOrder\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Class_level_NamePrefix_is_not_applied_when_action_sets_explicit_name()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("orders")]
            [McpTool(NamePrefix = "orders_")]
            public class OrdersController : ControllerBase
            {
                /// <summary>x</summary>
                [HttpGet("{id}")]
                [McpTool(Name = "customName")]
                public string GetOrder(int id) => "ok";
            }
            """;
        var result = GeneratorTestHarness.Run(src);
        Assert.Contains("\"customName\"", result.AllGeneratedSource);
        Assert.DoesNotContain("orders_customName", result.AllGeneratedSource);
    }

    [Fact]
    public void Class_level_AllowDestructive_suppresses_MCPGEN002_for_post_action()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("orders")]
            [McpTool(AllowDestructive = true)]
            public class OrdersController : ControllerBase
            {
                /// <summary>Creates an order.</summary>
                [HttpPost]
                [McpTool]
                public string Create() => "ok";
            }
            """;
        var result = GeneratorTestHarness.Run(src);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Optin_preserved_action_without_attribute_not_generated_but_annotated_one_is()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("orders")]
            [McpTool(NamePrefix = "x_")]
            public class OrdersController : ControllerBase
            {
                /// <summary>x</summary>
                [HttpGet("{id}")]
                public string NotExposedAction(int id) => "ok";

                /// <summary>y</summary>
                [HttpGet]
                [McpTool]
                public string ExposedAction() => "ok";
            }
            """;
        var result = GeneratorTestHarness.Run(src);
        // Positive control: the annotated action is generated with the prefix.
        Assert.Contains("\"x_exposedAction\"", result.AllGeneratedSource);
        // Opt-in: the un-annotated action produces no generated tool class.
        Assert.DoesNotContain("NotExposedAction", result.AllGeneratedSource);
        Assert.DoesNotContain("notExposedAction", result.AllGeneratedSource);
    }

    [Fact]
    public void Class_level_McpTool_with_no_annotated_actions_produces_no_tools()
    {
        // The most basic Option B invariant: a class-level [McpTool] sets defaults
        // only. With no action carrying its own [McpTool], nothing is exposed.
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("orders")]
            [McpTool(NamePrefix = "orders_")]
            public class OrdersController : ControllerBase
            {
                /// <summary>x</summary>
                [HttpGet("{id}")]
                public string GetOrder(int id) => "ok";

                /// <summary>y</summary>
                [HttpPost]
                public string Create() => "ok";
            }
            """;
        var result = GeneratorTestHarness.Run(src);
        Assert.Empty(result.AllGeneratedSource.Trim());
        Assert.DoesNotContain(result.Diagnostics, d => d.Id is "MCPGEN001" or "MCPGEN002");
    }

    [Fact]
    public void Action_level_AllowDestructive_still_works_without_class_attribute()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("orders")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Creates an order.</summary>
                [HttpPost]
                [McpTool(AllowDestructive = true)]
                public string Create() => "ok";
            }
            """;
        var result = GeneratorTestHarness.Run(src);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }
    // ------------------------------------------------------------------ #36 safety-hint defaults

    private static string SafetyController(string classAttr, string actions) => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        public record Filter(string Text);
        [Route("search")]
        {{classAttr}}
        public class SearchController : ControllerBase
        {
            {{actions}}
        }
        """;

    // The [McpServerTool(...)] line of one generated tool, picked by tool name.
    private static string ToolLine(GeneratorResult result, string toolName)
    {
        var line = result.AllGeneratedSource.Split('\n')
            .FirstOrDefault(l => l.Contains("McpServerTool(Name = \"" + toolName + "\""));
        Assert.True(line is not null, "tool " + toolName + " not generated:\n" + result.AllGeneratedSource);
        return line!;
    }

    [Fact]
    public void Class_level_ReadOnly_applies_to_post_actions()
    {
        var result = GeneratorTestHarness.Run(SafetyController("[McpTool(ReadOnly = true)]", """
            /// <summary>Searches with a filter body.</summary>
            [HttpPost("a")]
            [McpTool]
            public string Find([FromBody] Filter f) => "ok";
            """));

        Assert.Contains("ReadOnly = true, Destructive = false, Idempotent = true", ToolLine(result, "find"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Action_level_safety_hints_win_per_property_over_class_defaults()
    {
        var result = GeneratorTestHarness.Run(SafetyController(
            "[McpTool(ReadOnly = true, OpenWorld = true, AllowDestructive = true)]", """
            /// <summary>Searches with a filter body.</summary>
            [HttpPost("a")]
            [McpTool]
            public string Find([FromBody] Filter f) => "ok";

            /// <summary>Saves a search for later.</summary>
            [HttpPost("b")]
            [McpTool(ReadOnly = false)]
            public string Save([FromBody] Filter f) => "ok";

            /// <summary>Searches the local index only.</summary>
            [HttpPost("c")]
            [McpTool(OpenWorld = false)]
            public string Local([FromBody] Filter f) => "ok";

            /// <summary>Searches and resets the counter.</summary>
            [HttpPost("d")]
            [McpTool(Idempotent = false)]
            public string Counted([FromBody] Filter f) => "ok";

            /// <summary>Searches and drops stale results.</summary>
            [HttpPost("e")]
            [McpTool(Destructive = true)]
            public string Purge([FromBody] Filter f) => "ok";
            """));

        // Class default only.
        Assert.Contains("ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true", ToolLine(result, "find"));
        // ReadOnly = false on the action undoes the class ReadOnly and its implications (POST verb values).
        Assert.Contains("ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true", ToolLine(result, "save"));
        // OpenWorld overridden, the rest inherited.
        Assert.Contains("ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false", ToolLine(result, "local"));
        // Idempotent overridden; still read-only.
        Assert.Contains("ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = true", ToolLine(result, "counted"));
        // Action Destructive = true beats the class ReadOnly (more specific attribute wins), and the
        // idempotent value ReadOnly implied goes back to the verb's: a POST write is not safe to retry.
        Assert.Contains("ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true", ToolLine(result, "purge"));
    }

    [Fact]
    public void Class_ReadOnly_with_action_Destructive_keeps_verb_idempotency_for_writes()
    {
        var result = GeneratorTestHarness.Run(SafetyController("[McpTool(ReadOnly = true)]", """
            /// <summary>Patches the saved filter in place.</summary>
            [HttpPatch("p")]
            [McpTool(Destructive = true, AllowDestructive = true)]
            public string Patch([FromBody] Filter f) => "ok";

            /// <summary>Replaces the saved filter.</summary>
            [HttpPut("u")]
            [McpTool(Destructive = true, AllowDestructive = true)]
            public string Replace([FromBody] Filter f) => "ok";

            /// <summary>Replaces the saved filter, counting each call.</summary>
            [HttpPut("c")]
            [McpTool(Destructive = true, AllowDestructive = true, Idempotent = false)]
            public string Counted([FromBody] Filter f) => "ok";
            """));

        Assert.Contains("ReadOnly = false, Destructive = true, Idempotent = false", ToolLine(result, "patch"));
        Assert.Contains("ReadOnly = false, Destructive = true, Idempotent = true", ToolLine(result, "replace"));
        Assert.Contains("ReadOnly = false, Destructive = true, Idempotent = false", ToolLine(result, "counted"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id is "MCPGEN002" or "MCPGEN009");
    }

    [Fact]
    public void Action_ReadOnly_beats_class_Destructive_and_class_Idempotent_beats_ReadOnly_implication()
    {
        var result = GeneratorTestHarness.Run(SafetyController(
            "[McpTool(Destructive = true, Idempotent = false, AllowDestructive = true)]", """
            /// <summary>Searches with a filter body.</summary>
            [HttpGet("a")]
            [McpTool(ReadOnly = true)]
            public string Find(string q) => "ok";

            /// <summary>Gets a page and clears it.</summary>
            [HttpGet("b")]
            [McpTool]
            public string Take(string q) => "ok";
            """));

        Assert.Contains("ReadOnly = true, Destructive = false, Idempotent = false", ToolLine(result, "find"));
        Assert.Contains("ReadOnly = false, Destructive = true, Idempotent = false", ToolLine(result, "take"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN009");
    }

    [Fact]
    public void Class_level_Destructive_false_silences_MCPGEN002_for_post_actions()
    {
        var result = GeneratorTestHarness.Run(SafetyController("[McpTool(Destructive = false)]", """
            /// <summary>Creates a draft search.</summary>
            [HttpPost("a")]
            [McpTool]
            public string Draft([FromBody] Filter f) => "ok";
            """));

        Assert.Contains("ReadOnly = false, Destructive = false, Idempotent = false", ToolLine(result, "draft"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }
}
