using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

/// <summary>
/// MCPGEN006 ([McpToolBody] next to an existing body parameter), MCPGEN007 (a POST/PUT/PATCH
/// tool that sends no body) and MCPGEN008 (a GET/DELETE tool whose body is inferred, #32).
/// Shared by the controller and minimal-API pipelines.
/// </summary>
internal static class RequestBodyLint
{
    internal static void Report(SourceProductionContext spc, EndpointModel model)
    {
        if (model.Location is not { } loc) return;

        // A controller without [ApiController] never reads a JSON body; its collection of objects is
        // only a fallback body (#33), so there is no inference to report.
        if (model.HttpMethod is "GET" or "DELETE" && model.Kind != EndpointKind.Controller)
        {
            foreach (var p in model.Parameters)
            {
                if (!p.InferredBody) continue;
                // (#33) A minimal-API handler takes the parameter from DI when its type is a
                // registered service, which the generator cannot see.
                var why = model.Kind == EndpointKind.MinimalApi
                    ? "the minimal-API handler infers it as the body unless its type is a registered service, and ASP.NET Core rejects an inferred body on " + model.HttpMethod + " when it builds the endpoint; if it is a service, add [FromServices] so the tool leaves it out"
                    : "[ApiController] infers [FromBody] for its type; proxies and HTTP clients often drop a " + model.HttpMethod + " body";
                spc.ReportDiagnostic(Diagnostic.Create(
                    Diagnostics.InferredBodyOnGetOrDelete, loc.ToLocation(), model.ToolName, p.Name, model.HttpMethod, why));
            }
        }

        if (model.ToolBodyConflict is { } conflicting)
        {
            spc.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.ToolBodyConflict, loc.ToLocation(), model.ToolName, conflicting));
            return;
        }

        // A controller without [ApiController] takes an unattributed object from the query string
        // (flattened, #32): such a tool sends what the action binds, so there is nothing to hint.
        if (model.Kind == EndpointKind.Controller && HasFlattenedArgument(model)) return;

        // (#33) Nor when the endpoint could not read the body [McpToolBody] would send: a minimal-API
        // handler without HttpContext/HttpRequest/Stream/PipeReader, or an IFormCollection reader.
        if (!model.CanUseToolBody) return;

        if (!model.HasBody && model.HttpMethod is "POST" or "PUT" or "PATCH")
        {
            spc.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.NoRequestBody, loc.ToLocation(), model.ToolName, model.HttpMethod));
        }
    }

    private static bool HasFlattenedArgument(EndpointModel model)
    {
        foreach (var p in model.Parameters)
            if (p.IsFlattened) return true;
        return false;
    }
}
