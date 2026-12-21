namespace McpIt.Tool;

/// <summary>A diagnostic with a stable check identifier and an optional suggested fix.</summary>
public sealed record Finding(string Code, string Severity, string Message, string? Fix = null);
