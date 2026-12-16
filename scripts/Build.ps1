#requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\DesktopCommanderLocal.csproj'
$output = Join-Path $root 'artifacts\publish'
& dotnet restore $project --locked-mode
if ($LASTEXITCODE -ne 0) { throw 'Package restore failed.' }
& dotnet publish $project -c Release --no-restore -o $output
if ($LASTEXITCODE -ne 0) { throw 'Publish failed. Stop the local server before rebuilding.' }
$manager = Join-Path $root 'manager\DesktopCommander.Manager.csproj'
& dotnet restore $manager --locked-mode
if ($LASTEXITCODE -ne 0) { throw 'Manager restore failed.' }
& dotnet publish $manager -c Release --no-restore -o (Join-Path $root 'artifacts\manager')
if ($LASTEXITCODE -ne 0) { throw 'Manager publish failed. Close the manager before rebuilding.' }
