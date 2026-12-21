#!/usr/bin/env bash
set -euo pipefail
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
version=0.0.0-doctor.$(date +%s)
dotnet pack src/McpIt.Tool -c Release --no-restore -p:Version="$version" -o "$work/feed"
dotnet tool install McpIt.Tool --version "$version" --tool-path "$work/tools" --source "$work/feed"
cli="$work/tools/mcpit"
"$cli" doctor samples/SampleApi --strict "$@"
"$cli" doctor samples/SampleApi/SampleApi.csproj --json > "$work/report.json"
grep -q '"passed": true' "$work/report.json"

mkdir "$work/app"
echo '<Project Sdk="Microsoft.NET.Sdk.Web"/>' > "$work/app/App.csproj"
cd "$work/app"
expect_exit() {
  local code=0
  local expected=$1
  shift
  "$cli" doctor "$@" > "$work/result" || code=$?
  test "$code" = "$expected"
}
expect_exit 1 --json
grep -q 'MCPD001' "$work/result"
grep -q 'dotnet add package McpIt' "$work/result"
echo '<Project><ItemGroup><PackageReference Include="McpIt" /></ItemGroup></Project>' > App.csproj
expect_exit 0
expect_exit 1 --strict
expect_exit 2 --json --endpoint file:///tmp
cp App.csproj Second.csproj
expect_exit 2 --json
