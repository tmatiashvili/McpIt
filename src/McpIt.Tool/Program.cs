using System.Text.Json;
using McpIt.Tool;

const string usage = """
Usage: mcpit doctor [project.csproj | directory] [--endpoint URL] [--json] [--strict]

  Inspect a project without building it. Defaults to the current directory.
  --endpoint URL  Also check live tool discovery over HTTP(S). No tools are invoked.
  --json          Print machine-readable findings and counts.
  --strict        Fail on warnings as well as errors.

Exit codes: 0 passed, 1 diagnostics failed, 2 invalid arguments or project selection.
""";

if (args is [] or ["--help" or "-h"] or ["doctor", "--help" or "-h"])
{
    Console.WriteLine(usage);
    return args.Length == 0 ? 2 : 0;
}

bool json = args.Contains("--json");
bool strict = false;
string? target = null;
Uri? endpoint = null;

int Invalid(string message)
{
    if (json)
        Console.WriteLine(JsonSerializer.Serialize(new { error = message }));
    else
        Console.Error.WriteLine($"error: {message}\n{usage}");
    return 2;
}

if (args[0] != "doctor") return Invalid("Expected the doctor command.");
for (int i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--json": break;
        case "--strict": strict = true; break;
        case "--endpoint":
            if (endpoint != null || ++i == args.Length ||
                !Uri.TryCreate(args[i], UriKind.Absolute, out endpoint) ||
                endpoint.Scheme is not ("http" or "https") || endpoint.UserInfo.Length != 0)
                return Invalid("Provide one HTTP or HTTPS endpoint without embedded credentials.");
            break;
        default:
            if (target != null || args[i].StartsWith('-'))
                return Invalid("Expected a single project path and supported options.");
            target = args[i];
            break;
    }
}

var findings = new List<Finding>();
string project;
try
{
    project = Path.GetFullPath(target ?? ".");
    if (Directory.Exists(project))
    {
        var projects = Directory.GetFiles(project, "*.csproj");
        if (projects.Length != 1)
            return Invalid($"Found {projects.Length} projects in this directory. Specify a .csproj file.");
        project = projects[0];
    }
    if (!File.Exists(project) || !project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        return Invalid("Specify an existing .csproj file or its directory.");

    findings.AddRange(ProjectChecks.Inspect(project));
    findings.AddRange(SourceChecks.Inspect(SourceFiles(Path.GetDirectoryName(project)!).ToArray()));
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or JsonException)
{
    return Invalid($"Could not inspect the project ({ex.GetType().Name}). Check file permissions and project metadata.");
}

if (endpoint != null)
{
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    findings.AddRange(await EndpointChecks.InspectAsync(endpoint, http, timeout.Token));
}

int errors = findings.Count(f => f.Severity == "error");
int warnings = findings.Count(f => f.Severity == "warning");
bool passed = errors == 0 && (!strict || warnings == 0);
if (json)
{
    Console.WriteLine(JsonSerializer.Serialize(new { project, passed, errors, warnings, findings },
        new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
}
else
{
    Console.WriteLine($"McpIt doctor — {Path.GetFileName(project)}");
    foreach (var f in findings)
    {
        Console.WriteLine($"[{f.Severity.ToUpperInvariant()}] {f.Code}  {f.Message}");
        if (f.Fix != null) Console.WriteLine($"    {f.Fix}");
    }
    Console.WriteLine($"{(passed ? "Passed" : "Failed")} — {errors} errors, {warnings} warnings");
}
return passed ? 0 : 1;

static IEnumerable<string> SourceFiles(string root)
{
    var options = new EnumerationOptions
    {
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden,
        IgnoreInaccessible = false
    };
    foreach (var file in Directory.EnumerateFiles(root, "*.cs", options))
        yield return file;
    foreach (var directory in Directory.EnumerateDirectories(root, "*", options))
    {
        if (Path.GetFileName(directory) is "bin" or "obj" or "node_modules" ||
            Directory.EnumerateFiles(directory, "*.csproj").Any()) continue;
        foreach (var file in SourceFiles(directory)) yield return file;
    }
}
