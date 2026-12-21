using System.Diagnostics.Metrics;

namespace McpIt;

/// <summary>Instrumentation identifiers for OpenTelemetry and .NET diagnostics subscribers.</summary>
public static class McpItTelemetry
{
    /// <summary>Register with TracerProviderBuilder.AddSource.</summary>
    public const string SourceName = "McpIt";

    /// <summary>Register with MeterProviderBuilder.AddMeter.</summary>
    public const string MeterName = "McpIt";

    internal static readonly string? Version = typeof(McpItTelemetry).Assembly.GetName().Version?.ToString(3);
    internal static readonly Meter Meter = new(MeterName, Version);
}
