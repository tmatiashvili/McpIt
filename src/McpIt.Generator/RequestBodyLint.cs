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
                spc.ReportDiagnostic(Diagnostic.Create(
                    Diagnostics.InferredBodyOnGetOrDelete, loc.ToLocation(), model.ToolName, p.Name, model.HttpMethod));
            }
        }

        if (model.ToolBodyConflict is { } conflicting)
        {
            spc.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.ToolBodyConflict, loc.ToLocation(), model.ToolName, conflicting));
            return;
        }

        if (!model.HasBody && model.HttpMethod is "POST" or "PUT" or "PATCH")
        {
            spc.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.NoRequestBody, loc.ToLocation(), model.ToolName, model.HttpMethod));
        }
    }
}
