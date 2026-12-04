#!/usr/bin/env bash
# aot-publish-smoke.sh
#
# CI gate: publish McpIt.AotCheck with full native AOT, then scan the build
# output for any IL2xxx (trim) or IL3xxx (AOT) diagnostic that originates from
# McpIt source files or the McpIt assemblies. Exits 1 if any such diagnostic is
# found or if the publish fails.
#
# PublishAot is set in McpIt.AotCheck.csproj (on `dotnet publish` only), not on
# the command line: a -p: property is global and would also reach the
# netstandard2.0 projects (McpIt.Abstractions, McpIt.Generator), which fail
# with NETSDK1207 (#26).
#
# Requirements: .NET 10 SDK + native AOT toolchain (clang and zlib1g-dev on
# Linux, Xcode Command Line Tools on macOS, Visual C++ build tools on Windows).
#
# Usage (from the repository root):
#   bash benchmarks/aot-publish-smoke.sh

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
AOT_CHECK_PROJ="${REPO_ROOT}/benchmarks/McpIt.AotCheck/McpIt.AotCheck.csproj"
OUT_DIR="${REPO_ROOT}/artifacts/aot-smoke"

echo "=== AOT publish smoke: McpIt.AotCheck ==="
echo "Project:   ${AOT_CHECK_PROJ}"
echo "Output:    ${OUT_DIR}"
echo ""

# Keep a copy of stdout+stderr for post-publish grep.
BUILD_LOG="$(mktemp)"
trap 'rm -f "${BUILD_LOG}"' EXIT

# Start ILC from scratch: when ILC reports errors it still leaves its object file
# behind, so the next incremental publish would skip native compilation, print no
# diagnostics and pass.
rm -rf "${REPO_ROOT}"/benchmarks/McpIt.AotCheck/obj/Release/net10.0/*/native "${OUT_DIR}"

# The scan below runs even when the publish fails: AotCheck promotes IL2026 and
# IL3050 to errors, so an McpIt regression usually fails the publish itself.
set +e
dotnet publish "${AOT_CHECK_PROJ}" \
    -f net10.0 \
    -c Release \
    --output "${OUT_DIR}" \
    2>&1 | tee "${BUILD_LOG}"
PUBLISH_EXIT=${PIPESTATUS[0]}
set -e

echo ""
echo "=== Scanning for McpIt-origin AOT/trim diagnostics ==="

# Match IL2xxx/IL3xxx diagnostics (warnings or errors) whose origin is McpIt:
#   .../src/McpIt/QueryStringBuilder.cs(16): Trim analysis error IL2026: ...
#   ILC: AOT analysis warning IL3050: McpIt.Foo.Bar(): ...
#   ... warning IL2104: Assembly 'McpIt' produced trim warnings ...
# Every MSBuild line ends with the project path, which contains "McpIt", so
# matching the bare name would also catch third-party warnings; these patterns
# look at the source path, the member and the assembly name instead.
MCPIT_WARNINGS=$(grep -E "IL[23][0-9]{3}" "${BUILD_LOG}" \
    | grep -E "([/\\\\]src[/\\\\]McpIt[^/\\\\]*[/\\\\]|IL[23][0-9]{3}: McpIt[.:]|Assembly 'McpIt)" \
    | sort -u \
    || true)

if [[ -n "${MCPIT_WARNINGS}" ]]; then
    echo ""
    echo "FAIL: McpIt-origin AOT/trim diagnostics found:"
    echo "${MCPIT_WARNINGS}"
    exit 1
fi

if [[ "${PUBLISH_EXIT}" -ne 0 ]]; then
    echo ""
    echo "FAIL: dotnet publish exited with ${PUBLISH_EXIT} (see the output above)."
    exit 1
fi

echo "PASS: no McpIt-origin IL2xxx/IL3xxx diagnostics in the native AOT publish output."
