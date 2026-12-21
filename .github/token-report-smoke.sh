#!/usr/bin/env bash
# Exercise the Release CLI built by the solution, without a live MCP server.
set -euo pipefail
cli="$PWD/src/McpIt.TokenReport.Tool/bin/Release/net10.0/mcp-token-report.dll"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"

report() { dotnet "$cli" "$@"; }
expect_failure() {
  local code=0
  report "$@" >stdout.log 2>stderr.log || code=$?
  if [[ $code != 1 || ! -s stderr.log ]]; then
    echo "Expected CLI failure for $*" >&2
    cat stdout.log stderr.log >&2
    exit 1
  fi
}

cat > before.json <<'JSON'
{"tools":[{"name":"find","inputSchema":{"type":"object","properties":{}},"outputSchema":{"type":"object"}}]}
JSON
cat > after.json <<'JSON'
{"tools":[{"name":"find","inputSchema":{"properties":{},"type":"object"},"outputSchema":{"type":"object","properties":{"id":{"type":"integer"}}}}]}
JSON
cat > verbose.json <<'JSON'
{"tools":[{"name":"find","description":"Search for an order by its identifier","inputSchema":{"properties":{},"type":"object"},"outputSchema":{"type":"object"}}]}
JSON
report before.json --snapshot baseline.json
report baseline.json --baseline baseline.json --snapshot copy.json --max-increase 0 --fail-on-schema-change
cmp baseline.json copy.json
report after.json --baseline baseline.json --max-increase 0 --markdown >report.md
grep -iq 'output schema' report.md
expect_failure after.json --baseline baseline.json --fail-on-schema-change
report verbose.json --baseline baseline.json --fail-on-schema-change
expect_failure verbose.json --baseline baseline.json --max-increase 0 --snapshot candidate.json
test ! -e candidate.json
expect_failure before.json --baseline baseline.json --budget 0
expect_failure before.json --max-increase 5
expect_failure before.json --fail-on-schema-change
expect_failure before.json --baseline baseline.json --snapshot ./baseline.json
cmp baseline.json copy.json
expect_failure before.json --fail-on-breaking-change
report verbose.json --baseline baseline.json --fail-on-breaking-change
echo '{"tools":[]}' > empty.json
expect_failure empty.json --baseline baseline.json --json --fail-on-breaking-change --snapshot blocked.json
grep -q '"breakingChanges":\[{' stdout.log
test ! -e blocked.json
