using McpIt;
using Microsoft.AspNetCore.Mvc;

namespace McpItMvcApi.Controllers;

[ApiController]
[Route("api/orders")]
public sealed class OrdersController : ControllerBase
{
    /// <summary>Get an order by its numeric ID to check its shipping status.</summary>
    /// <param name="id">Order ID. Use 42 for the sample order.</param>
    [HttpGet("{id:int}")]
    [McpTool(Name = "getOrder")]
    public ActionResult<Order> GetOrder(int id)
    {
        if (id != 42)
            return NotFound();

        return new Order(id, "shipped");
    }
}

public sealed record Order(int Id, string Status);
