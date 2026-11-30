# OPTIONAL convenience wrapper of a simple-architecture-mcp Agent Skill; the skill calls the executable directly
# and works without this script (also where script execution is disabled). It runs the product's Skill CLI for one domain only:
#   simple-architecture-mcp skill __DOMAIN__ <command> [--option value]...
# No credentials here: simple-architecture-mcp reads them from its own settings. Result JSON on stdout, logs on stderr.
# Executable: $env:SIMPLE_ARCHITECTURE_MCP, else the path in executable.txt next to this script, else simple-architecture-mcp on PATH.
$domain = '__DOMAIN__'
$utf8 = New-Object System.Text.UTF8Encoding $false
[Console]::OutputEncoding = $utf8
$OutputEncoding = $utf8
$exe = $env:SIMPLE_ARCHITECTURE_MCP
if (-not $exe) {
    $file = Join-Path $PSScriptRoot 'executable.txt'
    if (Test-Path -LiteralPath $file) {
        $exe = (Get-Content -LiteralPath $file -TotalCount 1 -Encoding UTF8).Trim()
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { $exe = $null }
    }
}
if (-not $exe) {
    $found = Get-Command simple-architecture-mcp -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { $exe = $found.Source }
}
if (-not $exe) {
    [Console]::Out.WriteLine('{"v":1,"ok":false,"error":{"code":"not_installed","message":"simple-architecture-mcp was not found. Install it from its releases page, then run: simple-architecture-mcp skill install --client <agent>. Or set SIMPLE_ARCHITECTURE_MCP to its path."}}')
    exit 3
}
& $exe skill $domain @args
exit $LASTEXITCODE
