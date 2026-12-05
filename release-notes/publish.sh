#!/usr/bin/env bash
# Creates the GitHub releases missing for existing tags, using the CHANGELOG sections in this folder.
# Run from this folder with an authenticated gh CLI.
set -euo pipefail
REPO=tmatiashvili/McpIt
create() { gh release create "$1" --repo "$REPO" --verify-tag --title "$1 — $2" --notes-file "$1.md" --latest="${3:-false}"; }
create v1.5.1 "Fix MVC route tokens"
create v1.6.0 "[McpToolBody] for actions that read Request.Body"
create v1.6.1 "ForwardClientAddress"
create v1.7.0 "Timeouts, loopback HttpClient access, open-issue fixes"
create v1.8.0 "Per-tool timeouts and follow-ups"
create v1.8.1 "Unattributed parameters bound per endpoint kind"
create v1.8.2 "Single-string parameters sent as strings"
create v1.9.0 "Per-tool safety hints" true
