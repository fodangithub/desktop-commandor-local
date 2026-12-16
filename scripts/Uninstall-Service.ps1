#requires -Version 7.2
#requires -RunAsAdministrator
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$name = 'DesktopCommanderLocal'
$service = Get-Service -Name $name -ErrorAction Stop
if ($service.Status -ne 'Stopped') { Stop-Service -Name $name }
& (Join-Path $env:SystemRoot 'System32\sc.exe') delete $name
if ($LASTEXITCODE -ne 0) { throw 'Could not remove the service registration.' }
Write-Host "Service unregistered. Program files and settings remain in $env:ProgramFiles\$name and $env:ProgramData\$name."
