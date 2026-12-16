#requires -Version 7.2
[CmdletBinding(DefaultParameterSetName = 'Local')]
param(
    [Parameter(ParameterSetName = 'Service')][switch]$Service,
    [Parameter(ParameterSetName = 'Demo')][switch]$Demo
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\publish\DesktopCommanderLocal.exe'
$flags = @()
if ($Service) {
    $exe = Join-Path $env:ProgramFiles 'DesktopCommanderLocal\DesktopCommanderLocal.exe'
    $flags = @('--service')
} elseif ($Demo) {
    $flags = @('--data', (Join-Path $env:LOCALAPPDATA 'DesktopCommanderLocalDemo'))
}
$secret = & $exe token show @flags
try {
    if ($LASTEXITCODE -ne 0 -or $secret -cnotmatch '^[A-Za-z0-9_-]{43}$') { throw 'No valid token available.' }
    Set-Clipboard -Value $secret
    Write-Host 'Token copied. Clear the clipboard and any clipboard history after use.'
} finally { Remove-Variable -Name secret }
