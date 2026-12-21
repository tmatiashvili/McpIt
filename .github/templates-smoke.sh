#!/usr/bin/env bash
set -euo pipefail

feed=$(cd "${1:?Usage: templates-smoke.sh <packed NuGet directory>}" && pwd -P)
packages=("$feed"/McpIt.Templates.*.nupkg)
if [[ ${#packages[@]} != 1 || ! -f ${packages[0]} ]]; then
  echo "Expected one McpIt.Templates package in $feed" >&2
  exit 1
fi

# Installing the template directory directly bypasses the pack-time version rewrite.
root=$(cd "$(dirname "$0")/.." && pwd -P)
source_version=$(sed -n 's|.*<Version>\([^<]*\)</Version>.*|\1|p' "$root/Directory.Build.props")
for project in "$root"/src/McpIt.Templates/templates/*/*.csproj; do
  if [[ -z "$source_version" ]] || ! grep -Fq "Include=\"McpIt\" Version=\"$source_version\"" "$project"; then
    echo "Sync the McpIt reference in $project with Directory.Build.props ($source_version)." >&2
    exit 1
  fi
done

version=${packages[0]##*/McpIt.Templates.}
version=${version%.nupkg}
work=$(mktemp -d)
pid=
stop_app() {
  if [[ -n "$pid" ]]; then
    kill "$pid" 2>/dev/null || true
    wait "$pid" 2>/dev/null || true
    pid=
  fi
}
cleanup() {
  local code=$?
  if [[ "$code" != 0 && -f "$work/server.log" ]]; then cat "$work/server.log" >&2; fi
  stop_app
  rm -rf "$work"
}
trap cleanup EXIT
trap 'exit 1' INT TERM

cd "$work"
export HOME="$PWD" DOTNET_CLI_HOME="$PWD" NUGET_PACKAGES="$PWD/packages"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
ln -s "$feed" feed
# Ensure public packages with the same version cannot mask a broken local build.
cat > NuGet.Config <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="./feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="McpIt*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML

dotnet new install "${packages[0]}"

check_app() {
  local app=$1 route=$2 id=$3 expected=$4 url= i
  # Let Kestrel allocate a free port. Launch the DLL directly so we own the server PID.
  DOTNET_ENVIRONMENT=Development ASPNETCORE_ENVIRONMENT=Development \
    dotnet "$app/bin/Release/net10.0/$app.dll" --urls http://127.0.0.1:0 >server.log 2>&1 &
  pid=$!
  for ((i=0; i<150; i++)); do
    kill -0 "$pid" || return 1
    url=$(sed -n 's/.*Now listening on: \(http:\/\/127\.0\.0\.1:[0-9]*\).*/\1/p' server.log)
    if [[ -n "$url" ]]; then break; fi
    sleep 0.2
  done
  [[ -n "$url" ]] || { echo "Timed out waiting for $app" >&2; return 1; }
  local request=(curl -fsS --noproxy '*' --max-time 15)
  "${request[@]}" "$url/$route" >response
  grep -Fq "$expected" response
  "${request[@]}" "$url/mcp/playground" >response
  grep -Fq 'Tool playground' response
  local rpc=("${request[@]}" "$url/mcp" -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream')
  "${rpc[@]}" -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' >response
  grep -Eq '"name"[[:space:]]*:[[:space:]]*"getOrder"' response
  "${rpc[@]}" -d '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"getOrder","arguments":{"id":'"$id"'}}}' >response
  grep -Fq "$expected" response
  stop_app
  echo "$app passed REST, playground, MCP discovery and invocation checks."
}

for template in mcpit-api mcpit-mvc; do
  for major in 8 9 10; do
    app="Smoke${template#mcpit-}$major"
    tfm="net$major.0"
    case "$major" in
      8) dotnet new "$template" -n "$app" --framework "$tfm" --no-update-check ;;
      9) dotnet new "$template" -n "$app" -F "$tfm" --no-update-check ;;
      10) dotnet new "$template" -n "$app" --no-update-check ;;
    esac
    grep -Fq "Version=\"$version\"" "$app/$app.csproj"
    dotnet restore "$app" --configfile "$PWD/NuGet.Config"
    dotnet build "$app" -c Release -f "$tfm" --no-restore
  done
  if [[ "$template" == mcpit-api ]]; then
    check_app "$app" orders/7 7 order-7
  else
    check_app "$app" api/orders/42 42 shipped
  fi
done
