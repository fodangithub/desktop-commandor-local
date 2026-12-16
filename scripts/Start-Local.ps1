#requires -Version 7.2
[CmdletBinding()]
param([switch]$Background)

$ErrorActionPreference = 'Stop'
$port = 9999
$portFile = Join-Path $env:LOCALAPPDATA 'DesktopCommanderLocal\port.txt'
if ((Test-Path -LiteralPath $portFile)) {
    $port = [int](Get-Content -LiteralPath $portFile -Raw)
    if ($port -lt 1 -or $port -gt 65535) { throw 'Invalid saved port.' }
}
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'artifacts\publish\DesktopCommanderLocal.exe'
if (!(Test-Path -LiteralPath $exe)) { & (Join-Path $PSScriptRoot 'Build.ps1') }
$data = Join-Path $env:LOCALAPPDATA 'DesktopCommanderLocal'
& $exe init
if ($LASTEXITCODE -ne 0) { throw 'Could not initialize local settings.' }
if (!$Background) {
    & $exe serve
    if ($LASTEXITCODE -ne 0) { throw 'Server stopped unexpectedly.' }
    return
}

$log = Join-Path $data 'server.log'
$errors = Join-Path $data 'errors.log'
if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
    throw "TCP port $port is in use. No server was started."
}
$server = Start-Process -FilePath $exe -ArgumentList 'serve' -WorkingDirectory (Split-Path -Parent $exe) -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError $errors
$deadline = [datetime]::UtcNow.AddSeconds(15)
do {
    if ($server.HasExited) { throw "Server could not start. See $errors and $log." }
    if (Get-NetTCPConnection -State Listen -OwningProcess $server.Id -LocalAddress '127.0.0.1' -LocalPort $port -ErrorAction SilentlyContinue) {
        Write-Host "Local MCP server running at http://127.0.0.1:$($port)/mcp (PID $($server.Id))."
        return
    }
    Start-Sleep -Milliseconds 200
} while ([datetime]::UtcNow -lt $deadline)
throw "Server did not become ready in time. See $errors and $log."
