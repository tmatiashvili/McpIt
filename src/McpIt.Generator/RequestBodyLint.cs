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

        if (model.HttpMethod is "GET" or "DELETE")
        {
            foreach (var p in model.Parameters)
            {
                if (!p.InferredBody) continue;
                var why = model.Kind == EndpointKind.MinimalApi
                    ? "the minimal-API handler infers its body from the parameter's type, and ASP.NET Core rejects an inferred body on " + model.HttpMethod + " when it builds the endpoint"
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
