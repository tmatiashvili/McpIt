using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpIt.TokenReport;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace McpIt.Tool;

/// <summary>Build and inspect a trusted project without starting its host or invoking endpoints.</summary>
internal static class CatalogExporter
{
    public static async Task<string> ExportAsync(string project, CancellationToken cancellationToken)
    {
        var settings = await PropertiesAsync(project, ["-target:Restore", "-getProperty:TargetFramework,TargetFrameworks"], cancellationToken);
        var framework = settings.GetProperty("TargetFramework").GetString();
        if (string.IsNullOrEmpty(framework))
        {
            var targets = settings.GetProperty("TargetFrameworks").GetString()!
                .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            framework = targets.Contains("net10.0") ? "net10.0" : targets.FirstOrDefault();
        }
        if (string.IsNullOrEmpty(framework))
            throw new InvalidOperationException("Project has no target framework.");

        var build = await PropertiesAsync(project, ["-target:Build", $"-property:TargetFramework={framework}",
            "-getProperty:TargetPath,TargetFramework"], cancellationToken);
        var path = build.GetProperty("TargetPath").GetString()!;
        var context = new ProjectContext(path);
        try
        {
            return Serialize(context.LoadFromAssemblyPath(path));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"Cannot read generated catalog from {path}: {ex.GetBaseException().Message}", ex);
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task<JsonElement> PropertiesAsync(string project, string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(project)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("msbuild");
        start.ArgumentList.Add(project);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
        var json = await output;
        var diagnostics = await error;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"MSBuild failed: {diagnostics} {json}".TrimEnd());
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("Properties").Clone();
    }

    // Resolve application dependencies beside the target while sharing SDK, DI and framework types.
    private sealed class ProjectContext(string path) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(path);

        protected override Assembly? Load(AssemblyName name)
        {
            try { return Default.LoadFromAssemblyName(name); }
            catch (FileNotFoundException)
            {
                return _resolver.ResolveAssemblyToPath(name) is { } file ? LoadFromAssemblyPath(file) : null;
            }
        }
    }

    internal static string Serialize(Assembly assembly)
    {
        var catalog = assembly.GetType("McpIt.Generated.McpItToolCatalog");
        if (catalog?.GetProperty("Tools")?.GetValue(null) is not IEnumerable descriptors)
            throw new InvalidOperationException("No generated McpIt catalog found. Check the analyzer and [McpTool] endpoints.");

        var wrappers = assembly.GetExportedTypes()
            .Where(t => t.IsAbstract && t.IsSealed && t.IsDefined(typeof(McpServerToolTypeAttribute)))
            .Select(t => t.GetMethod("Invoke", BindingFlags.Static | BindingFlags.Public))
            .OfType<MethodInfo>()
            .Where(m => m.GetParameters().FirstOrDefault()?.ParameterType.FullName == "McpIt.IMcpEndpointInvoker")
            .ToDictionary(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name!, StringComparer.Ordinal);

        var services = new ServiceCollection();
        services.AddHttpContextAccessor();
        foreach (var invoker in wrappers.Values.Select(m => m.GetParameters()[0].ParameterType).Distinct())
            services.AddSingleton(invoker, _ => throw new NotSupportedException());
        using var provider = services.BuildServiceProvider();
        var options = new McpServerToolCreateOptions { Services = provider };
        var tokenizer = new HeuristicTokenizer();
        var tools = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            var row = JsonSerializer.SerializeToNode(descriptor, JsonSerializerOptions.Web)!.AsObject();
            var name = row["name"]!.GetValue<string>();
            if (!wrappers.TryGetValue(name, out var method))
                throw new InvalidOperationException($"No generated wrapper for '{name}'.");
            var attributes = method.GetCustomAttribute<McpServerToolAttribute>()!;
            var tool = McpServerTool.Create(method, target: null, options).ProtocolTool;
            row["inputSchema"] = JsonNode.Parse(tool.InputSchema.GetRawText());
            if (tool.OutputSchema is { } output)
                row["outputSchema"] = JsonNode.Parse(output.GetRawText());
            row["idempotent"] = attributes.Idempotent;
            row["openWorld"] = attributes.OpenWorld;
            var scope = method.DeclaringType!.GetField("RequiredScope", BindingFlags.Static | BindingFlags.NonPublic);
            row["requiredScope"] = scope?.GetRawConstantValue() as string;
            if (scope == null && method.GetParameters().Any(p => p.ParameterType == typeof(Microsoft.AspNetCore.Http.IHttpContextAccessor)))
                row["scopeUnknown"] = true;
            var contract = new ToolDescriptor(name, row["description"]?.GetValue<string>(),
                ToolSnapshot.Canonicalize(tool.InputSchema.GetRawText()));
            row["estimatedTokens"] = TokenReporter.Analyze([contract], tokenizer).TotalTokens;
            tools.Add(name, row);
        }
        return JsonSerializer.Serialize(new { snapshotVersion = 1, tools = tools.Values },
            new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });
    }
}
