using System.Reflection;
using System.Text.Json;
using McpIt;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt.Generator.Tests;

/// <summary>One loopback call as the generated tool made it.</summary>
public sealed record RecordedCall(string Method, string Path, string? Query, object? Body, Type? BodyType);

/// <summary>
/// Compiles a generator run, loads the result and calls a generated tool's Invoke method with a
/// recording invoker, so a test can check the exact loopback request (verb, path, query, body)
/// and the input schema the MCP SDK builds from the generated signature.
/// </summary>
public sealed class GeneratedToolRunner
{
    private readonly Assembly _assembly;
    public GeneratorResult Result { get; }

    private GeneratedToolRunner(GeneratorResult result, Assembly assembly)
    {
        Result = result;
        _assembly = assembly;
    }

    public static GeneratedToolRunner Compile(string source)
    {
        var (result, output) = GeneratorTestHarness.RunWithCompilation(source);
        var errors = result.CompilationDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "Generated code did not compile:\n" + string.Join("\n", errors.Select(e => e.ToString())) +
            "\n\n" + result.AllGeneratedSource);

        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return new GeneratedToolRunner(result, Assembly.Load(pe.ToArray()));
    }

    /// <summary>Creates an instance of a type from the compiled source and sets its properties.</summary>
    public object Create(string typeName, Dictionary<string, object?> properties)
    {
        var type = _assembly.GetType(typeName, throwOnError: true)!;
        var instance = Activator.CreateInstance(type)!;
        foreach (var (name, value) in properties)
            type.GetProperty(name)!.SetValue(instance, value);
        return instance;
    }

    /// <summary>A <c>T[]</c> (or <c>List&lt;T&gt;</c>) of a type from the compiled source holding <paramref name="items"/>.</summary>
    public object Collection(string elementTypeName, bool list, params object[] items)
    {
        var type = _assembly.GetType(elementTypeName, throwOnError: true)!;
        if (list)
        {
            var result = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!;
            foreach (var item in items) result.Add(item);
            return result;
        }
        var array = Array.CreateInstance(type, items.Length);
        for (var i = 0; i < items.Length; i++) array.SetValue(items[i], i);
        return array;
    }

    public MethodInfo InvokeMethod(string generatedTypeName) =>
        _assembly.GetType(generatedTypeName, throwOnError: true)!
            .GetMethod("Invoke", BindingFlags.Public | BindingFlags.Static)!;

    /// <summary>The MCP input schema the SDK builds for the generated tool.</summary>
    public JsonElement Schema(string generatedTypeName)
    {
        var services = new ServiceCollection()
            .AddSingleton<IMcpEndpointInvoker>(_ => throw new NotSupportedException())
            .BuildServiceProvider();
        var tool = McpServerTool.Create(
            InvokeMethod(generatedTypeName), target: null, new McpServerToolCreateOptions { Services = services });
        return tool.ProtocolTool.InputSchema;
    }

    /// <summary>The MCP output schema the SDK builds for the generated tool (#22); null when it has none.</summary>
    public JsonElement? OutputSchema(string generatedTypeName)
    {
        var services = new ServiceCollection()
            .AddSingleton<IMcpEndpointInvoker>(_ => throw new NotSupportedException())
            .BuildServiceProvider();
        var tool = McpServerTool.Create(
            InvokeMethod(generatedTypeName), target: null, new McpServerToolCreateOptions { Services = services });
        return tool.ProtocolTool.OutputSchema;
    }

    public string[] Required(string generatedTypeName)
    {
        var schema = Schema(generatedTypeName);
        return schema.TryGetProperty("required", out var req)
            ? req.EnumerateArray().Select(e => e.GetString()!).ToArray()
            : Array.Empty<string>();
    }

    /// <summary>
    /// Calls the generated tool. Arguments not in <paramref name="args"/> get the parameter's
    /// default value, as the MCP SDK does for an argument the caller left out; a parameter with
    /// no default that is left out fails the test.
    /// </summary>
    public RecordedCall Call(string generatedTypeName, Dictionary<string, object?>? args = null)
    {
        args ??= new Dictionary<string, object?>();
        var invoker = new RecordingInvoker();
        var method = InvokeMethod(generatedTypeName);
        var values = method.GetParameters().Select(p =>
        {
            if (p.ParameterType == typeof(IMcpEndpointInvoker)) return invoker;
            if (p.ParameterType == typeof(CancellationToken)) return CancellationToken.None;
            if (args.TryGetValue(p.Name!, out var v)) return v;
            Assert.True(p.HasDefaultValue, $"Parameter '{p.Name}' has no default value, so a call without it fails.");
            return p.DefaultValue;
        }).ToArray();

        // Generated tools return Task<CallToolResult> (#17/#18); only the recorded request matters here.
        ((Task)method.Invoke(null, values)!).GetAwaiter().GetResult();
        return Assert.Single(invoker.Calls);
    }

    /// <summary>
    /// Calls the generated tool with an invoker that answers <paramref name="response"/> and builds
    /// the result with <see cref="McpToolResults.Create"/>, as <see cref="HttpClientMcpEndpointInvoker"/> does.
    /// </summary>
    public CallToolResult CallWithResponse(string generatedTypeName, McpEndpointResponse response,
        Dictionary<string, object?>? args = null)
    {
        args ??= new Dictionary<string, object?>();
        var invoker = new AnsweringInvoker(response);
        var method = InvokeMethod(generatedTypeName);
        var values = method.GetParameters().Select(p =>
        {
            if (p.ParameterType == typeof(IMcpEndpointInvoker)) return invoker;
            if (p.ParameterType == typeof(CancellationToken)) return CancellationToken.None;
            if (args.TryGetValue(p.Name!, out var v)) return v;
            return p.DefaultValue;
        }).ToArray();
        return ((Task<CallToolResult>)method.Invoke(null, values)!).GetAwaiter().GetResult();
    }

    private sealed class AnsweringInvoker(McpEndpointResponse response) : IMcpEndpointInvoker
    {
        public Task<string> InvokeAsync(string httpMethod, string relativePath, string? queryString,
            string? jsonBody, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CallToolResult> InvokeToolAsync(string httpMethod, string relativePath, string? queryString,
            object? body, Type? bodyType, McpToolOutputShape? output, CancellationToken cancellationToken = default)
            => Task.FromResult(McpToolResults.Create(response, output, new McpEndpointsOptions()));
    }

    private sealed class RecordingInvoker : IMcpEndpointInvoker
    {
        public List<RecordedCall> Calls { get; } = new();

        public Task<string> InvokeAsync(string httpMethod, string relativePath, string? queryString,
            string? jsonBody, CancellationToken cancellationToken = default)
        {
            Calls.Add(new RecordedCall(httpMethod, relativePath, queryString, jsonBody, null));
            return Task.FromResult("ok");
        }

        public Task<string> InvokeAsync(string httpMethod, string relativePath, string? queryString,
            object? body, Type? bodyType, CancellationToken cancellationToken = default)
        {
            Calls.Add(new RecordedCall(httpMethod, relativePath, queryString, body, bodyType));
            return Task.FromResult("ok");
        }
    }
}
