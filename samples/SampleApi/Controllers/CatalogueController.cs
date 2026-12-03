using McpIt;
using Microsoft.AspNetCore.Mvc;

namespace SampleApi.Controllers;

// Uses the default Web API template route, "api/[controller]". McpIt expands the MVC route
// tokens ([controller], [action], [area]) at build time, so the generated tool loops back to
// GET /api/Catalogue/countries/{id}, the same URL MVC registers.
[ApiController]
[McpTool(Category = "Catalogue")]
[Route("api/[controller]")]
public class CatalogueController : ControllerBase
{
    private static readonly string[] Countries = ["Kazakhstan", "Türkiye", "Georgia"];

    /// <summary>Gets the name of a shipping destination country by its catalogue id (1-based).</summary>
    /// <param name="id">Catalogue id of the country, starting at 1.</param>
    [HttpGet("countries/{id}")]
    [McpTool]
    public ActionResult<string> GetCountry(int id) =>
        id >= 1 && id <= Countries.Length ? Countries[id - 1] : NotFound();
}
