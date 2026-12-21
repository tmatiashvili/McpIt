; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MCPGEN001 | McpIt | Warning | MCP tool has no description; add an XML <summary> or [Description].
MCPGEN002 | McpIt | Warning | Destructive operation exposed as an MCP tool without [McpTool(AllowDestructive = true)].
MCPGEN003 | McpIt | Warning | Route contains an unresolved {version:apiVersion} token; add [ApiVersion]/[MapToApiVersion].
MCPGEN004 | McpIt | Info | MCP tool description is too short (under 4 words or just the name/title) to be discoverable.
MCPGEN005 | McpIt | Info | MCP tool parameters have no XML <param> or [Description].
MCPGEN006 | McpIt | Warning | [McpToolBody] is ignored because the action already has a request-body parameter.
MCPGEN007 | McpIt | Info | MCP tool for a POST/PUT/PATCH endpoint sends no request body; add [McpToolBody] if the action reads Request.Body itself.
MCPGEN008 | McpIt | Info | MCP tool sends a parameter as an inferred JSON body on a GET/DELETE request; add [FromQuery] (or [FromBody] to keep it).
MCPGEN009 | McpIt | Error | [McpTool] sets ReadOnly = true together with AllowDestructive = true or Destructive = true.
MCPGEN010 | McpIt | Warning | MCP tool action has multiple route templates.
