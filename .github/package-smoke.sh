#!/usr/bin/env bash
set -euo pipefail
major=$1
work=$(mktemp -d)
version=2.0.1-smoke.$(date +%s)
for project in McpIt.Abstractions McpIt; do
  dotnet pack "src/$project" -c Release -o "$work/feed" -p:Version="$version"
done
cd "$work"
dotnet new globaljson --sdk-version "$major.0.100" --roll-forward latestFeature
dotnet --version | grep "^$major\."
dotnet new web -n Consumer --no-restore
cd Consumer
dotnet add package McpIt --version "$version" --no-restore
cat > Program.cs <<'CS'
using McpIt;
using Microsoft.AspNetCore.Mvc;
using ModelContextProtocol.Server;
using System.Reflection;

var tools = typeof(Program).Assembly.GetTypes()
    .SelectMany(t => t.GetMethods())
    .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name);
if (!tools.Contains("packageSmoke"))
    throw new Exception("NuGet consumer failed to discover the generated tool.");

[ApiController, Route("smoke")]
public class SmokeController : ControllerBase
{
    [HttpGet, McpTool(Name = "packageSmoke")]
    [System.ComponentModel.Description("Verify packaged tool discovery.")]
    public string Get(string @event, string invoker) => @event + invoker;
}
CS
dotnet restore --source "$work/feed" --source https://api.nuget.org/v3/index.json
dotnet run --no-restore
