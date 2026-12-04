using System.ComponentModel;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace McpIt.IntegrationTests.SafetyHints;

// (#36) Endpoints for SafetyHintOverrideTests: [McpTool] ReadOnly / Destructive / Idempotent /
// OpenWorld overrides of the verb-based safety hints, on controller actions, a controller class
// default, a minimal-API method group and a lambda. Every tool name starts with "hint_".

/// <summary>A search filter sent as the JSON body.</summary>
public class HintQuery
{
    public string? Text { get; set; }
    public List<int>? Ids { get; set; }
}

[ApiController]
public class HintController : ControllerBase
{
    /// <summary>Searches zanzibar fares with a large filter body. Nothing is written.</summary>
    /// <param name="query">The filter.</param>
    [HttpPost("hint/search")]
    [McpTool(Name = "hint_post_readOnly", ReadOnly = true)]
    public string Search([FromBody] HintQuery query) => $"found:{query.Text}|{string.Join(",", query.Ids ?? [])}";

    /// <summary>Reads the next page of a server-side cursor: read-only but not idempotent.</summary>
    /// <param name="query">The filter.</param>
    [HttpPost("hint/cursor")]
    [McpTool(Name = "hint_post_readOnly_notIdempotent", ReadOnly = true, Idempotent = false)]
    public string Cursor([FromBody] HintQuery query) => $"page:{query.Text}";

    /// <summary>Creates a draft that only adds data and never overwrites.</summary>
    /// <param name="query">The draft.</param>
    [HttpPost("hint/draft")]
    [McpTool(Name = "hint_post_notDestructive", Destructive = false)]
    public string Draft([FromBody] HintQuery query) => $"draft:{query.Text}";

    /// <summary>Sends a message to an external partner system.</summary>
    /// <param name="query">The message.</param>
    [HttpPost("hint/partner")]
    [McpTool(Name = "hint_post_openWorld", OpenWorld = true, AllowDestructive = true)]
    public string Partner([FromBody] HintQuery query) => $"sent:{query.Text}";

    /// <summary>Books a seat: a real write with no overrides.</summary>
    /// <param name="query">The booking.</param>
    [HttpPost("hint/book")]
    [McpTool(Name = "hint_post_plain", AllowDestructive = true)]
    public string Book([FromBody] HintQuery query) => $"booked:{query.Text}";

    /// <summary>Purges a cache through a GET (legacy route): marked destructive.</summary>
    [HttpGet("hint/purge")]
    [McpTool(Name = "hint_get_destructive", Destructive = true, AllowDestructive = true)]
    public string Purge() => "purged";
}

/// <summary>A controller whose class-level [McpTool] makes its actions read-only by default.</summary>
[ApiController]
[McpTool(ReadOnly = true)]
public class HintReadOnlyClassController : ControllerBase
{
    /// <summary>Previews a price: inherits the class read-only default.</summary>
    /// <param name="query">The basket.</param>
    [HttpPost("hint/class/preview")]
    [McpTool(Name = "hint_cls_preview")]
    public string Preview([FromBody] HintQuery query) => $"preview:{query.Text}";

    /// <summary>Confirms a booking: overrides the class default with ReadOnly = false.</summary>
    /// <param name="query">The booking.</param>
    [HttpPost("hint/class/confirm")]
    [McpTool(Name = "hint_cls_confirm", ReadOnly = false, AllowDestructive = true)]
    public string Confirm([FromBody] HintQuery query) => $"confirmed:{query.Text}";
}

public static class HintHandlers
{
    /// <summary>Calculates a quote from a basket body (minimal-API method group). Nothing is written.</summary>
    /// <param name="query">The basket.</param>
    [McpTool(Name = "hint_group_readOnly", ReadOnly = true)]
    public static string Quote(HintQuery query) => $"quote:{query.Text}";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/hint/group/quote", Quote);
        app.MapPost("/hint/lambda/lookup",
            [McpTool(Name = "hint_lambda_readOnly", ReadOnly = true)]
            [Description("Looks up items by a list of ids (minimal-API lambda). Nothing is written.")]
            (HintQuery query) => $"lookup:{string.Join(",", query.Ids ?? [])}");
    }
}
