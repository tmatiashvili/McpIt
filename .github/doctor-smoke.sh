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

"$cli" catalog export --project samples/SampleApi --output "$work/catalog.json"
"$cli" catalog export --project samples/SampleApi/SampleApi.csproj > "$work/copy.json"
python3 - "$work/catalog.json" "$work/copy.json" <<'PYTHON'
import json, sys
catalog, copy = (json.load(open(path)) for path in sys.argv[1:])
assert catalog == copy
tools = {t["name"]: t for t in catalog["tools"]}
assert tools["cancelOrder"]["requiredScope"] == "orders:write"
assert tools["getOrder"]["estimatedTokens"] > 0
assert "getThing" in tools
PYTHON
"$cli" catalog diff "$work/catalog.json" "$work/copy.json" --fail-on-breaking-change
echo '{"tools":[]}' > "$work/empty.json"
code=0
"$cli" catalog diff "$work/catalog.json" "$work/empty.json" --fail-on-breaking-change --json > "$work/diff.json" || code=$?
test "$code" = 1
grep -q '"breakingChanges":\[{' "$work/diff.json"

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
