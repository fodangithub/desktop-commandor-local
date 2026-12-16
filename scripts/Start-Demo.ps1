#requires -Version 7.2
[CmdletBinding()]
param([switch]$PrepareOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'artifacts\publish\DesktopCommanderLocal.exe'
if (!(Test-Path -LiteralPath $exe)) { & (Join-Path $PSScriptRoot 'Build.ps1') }
$data = Join-Path $env:LOCALAPPDATA 'DesktopCommanderLocalDemo'
$project = Join-Path $root 'artifacts\demo-project'
if (!(Test-Path -LiteralPath $project)) {
    [void](New-Item -ItemType Directory -Path $project)
    foreach ($pattern in '*.cs','*.csproj','packages.lock.json') {
        Copy-Item -Path (Join-Path $root "demo\$pattern") -Destination $project
    }
    & dotnet restore "$project\Calculator.Tests.csproj" --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'Demo restore failed. Restore the demo manually before using it.' }
}
if (!(Test-Path -LiteralPath "$project\obj\project.assets.json")) { throw 'Run dotnet restore --locked-mode in artifacts\demo-project.' }
& $exe init --data $data
if ($LASTEXITCODE -ne 0) { throw 'Could not create separate demo settings.' }
$configFile = Join-Path $data 'workspaces.json'
if (!(Get-Content -LiteralPath $configFile -Raw | ConvertFrom-Json).workspaces.Count -and !(Test-Path -LiteralPath "$data\.prepared")) {
    @{ workspaces = @(@{ name = 'demo'; path = $project; commands = @('diagnostics','build','test') }) } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $configFile -Encoding utf8
}
Set-Content -LiteralPath "$data\.prepared" -Value '1'
if ($PrepareOnly) { return }
Write-Host 'The demo can run project code under your Windows identity. Press Ctrl+C to stop.'
& $exe serve --data $data --port 19999
if ($LASTEXITCODE -ne 0) { throw 'Demo server stopped unexpectedly.' }
