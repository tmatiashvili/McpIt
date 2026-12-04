using McpIt;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace McpIt.IntegrationTests.Structured;

// Controllers turned into MCP tools by the McpIt generator running over this test project, for
// StructuredOutputTests (issue #22: outputSchema and structuredContent).

public sealed class StructuredOrder
{
    public int Id { get; set; }
    public string Status { get; set; } = "";
    public decimal Total { get; set; }
}

[ApiController]
[Route("structured/orders")]
public class StructuredOrdersController : ControllerBase
{
    /// <summary>Gets an order; id 0 is not found.</summary>
    /// <param name="id">The order id.</param>
    [HttpGet("{id:int}")]
    [McpTool(Name = "structured_getOrder")]
    public async Task<ActionResult<StructuredOrder>> GetAsync(int id)
    {
        await Task.Yield();
        if (id == 0) return NotFound();
        return new StructuredOrder { Id = id, Status = "paid", Total = 12.5m };
    }

    /// <summary>Lists orders.</summary>
    [HttpGet]
    [McpTool(Name = "structured_listOrders")]
    public List<StructuredOrder> List() =>
        [new StructuredOrder { Id = 1, Status = "paid" }, new StructuredOrder { Id = 2, Status = "new" }];

    /// <summary>Gets an order through an untyped result.</summary>
    /// <param name="id">The order id.</param>
    [HttpGet("untyped/{id:int}")]
    [McpTool(Name = "structured_untyped")]
    [ProducesResponseType(typeof(StructuredOrder), StatusCodes.Status200OK)]
    public IActionResult Untyped(int id) => Ok(new StructuredOrder { Id = id, Status = "paid" });

    /// <summary>Gets an order without structured output.</summary>
    /// <param name="id">The order id.</param>
    [HttpGet("plain/{id:int}")]
    [McpTool(Name = "structured_optOut", StructuredOutput = false)]
    public StructuredOrder OptOut(int id) => new() { Id = id, Status = "paid" };

    /// <summary>Gets an order, projected to a few fields.</summary>
    /// <param name="id">The order id.</param>
    [HttpGet("shaped/{id:int}")]
    [McpTool(Name = "structured_shaped")]
    [McpToolOutput(Fields = new[] { "id" })]
    public StructuredOrder Shaped(int id) => new() { Id = id, Status = "paid" };
}
