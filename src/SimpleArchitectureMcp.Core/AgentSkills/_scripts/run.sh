#!/bin/sh
# OPTIONAL convenience wrapper of a simple-architecture-mcp Agent Skill; the skill calls the executable directly
# and works without this script (also where script execution is disabled). It runs the product's Skill CLI for one domain only:
#   simple-architecture-mcp skill __DOMAIN__ <command> [--option value]...
# No credentials here: simple-architecture-mcp reads them from its own settings. Result JSON on stdout, logs on stderr.
# Executable: $SIMPLE_ARCHITECTURE_MCP, else the path in executable.txt next to this script, else simple-architecture-mcp on PATH.
domain=__DOMAIN__
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
exe=${SIMPLE_ARCHITECTURE_MCP:-}
if [ -z "$exe" ] && [ -f "$here/executable.txt" ]; then
  exe=$(head -n 1 "$here/executable.txt" | tr -d '\r')
  [ -f "$exe" ] || exe=
fi
if [ -z "$exe" ]; then
  exe=$(command -v simple-architecture-mcp 2>/dev/null || command -v simple-architecture-mcp.exe 2>/dev/null || true)
fi
if [ -z "$exe" ]; then
  echo '{"v":1,"ok":false,"error":{"code":"not_installed","message":"simple-architecture-mcp was not found. Install it from its releases page, then run: simple-architecture-mcp skill install --client <agent>. Or set SIMPLE_ARCHITECTURE_MCP to its path."}}'
  exit 3
fi
exec "$exe" skill "$domain" "$@"
