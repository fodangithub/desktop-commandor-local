#requires -Version 7.2
[CmdletBinding()]
param([switch]$Service)
$ErrorActionPreference = 'Stop'
$port = 9999
$portFile = Join-Path $env:LOCALAPPDATA 'DesktopCommanderLocal\port.txt'
if ((Test-Path -LiteralPath $portFile) -and !$Service) {
    $port = [int](Get-Content -LiteralPath $portFile -Raw)
    if ($port -lt 1 -or $port -gt 65535) { throw 'Invalid saved port.' }
}
. (Join-Path $PSScriptRoot '..\tests\Mcp.ps1')
$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\publish\DesktopCommanderLocal.exe'
$flags = @()
if ($Service) {
    $exe = Join-Path $env:ProgramFiles 'DesktopCommanderLocal\DesktopCommanderLocal.exe'
    $flags = @('--service')
}
$script:endpoint = "http://127.0.0.1:$port/mcp"
$script:credential = & $exe token show @flags
try {
    if ($LASTEXITCODE -ne 0 -or !$script:credential) { throw 'Cannot access the local token.' }
    $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $port)
    Assert-Check ($listeners.Count -eq 1 -and $listeners[0].LocalAddress -eq '127.0.0.1') "only loopback on port $port"
    $process = Get-Process -Id $listeners[0].OwningProcess
    Assert-Check ($process.Path -eq [IO.Path]::GetFullPath($exe)) 'expected process owns the listening port'
    Assert-Check ((Send-McpRequest -Bearer '' -Body '{}').StatusCode -eq 401) 'missing bearer token rejected'
    Assert-Check ((Send-McpRequest -Bearer ('x' * 43) -Body '{}').StatusCode -eq 401) 'invalid bearer token rejected'
    Write-Host "PASS  $script:endpoint (PID $($process.Id)), loopback only, missing and incorrect tokens rejected"
    Test-McpEndpoint
    $catalog = Invoke-Tool list_workspaces
    Write-Host "PASS  Authenticated. $($catalog.workspaces.Count) approved workspace(s)."
    $catalog.workspaces | Select-Object name, commands
} finally { Remove-Variable -Name credential -Scope Script }
