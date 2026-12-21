using System.Diagnostics;

namespace McpIt;

/// <summary>Activity source shared by McpIt loopback calls and tool searches.</summary>
public static class McpItActivitySource
{
    /// <summary>Subscribe using <see cref="McpItTelemetry.SourceName"/>.</summary>
    public static readonly ActivitySource Source = new(McpItTelemetry.SourceName, McpItTelemetry.Version);
}
