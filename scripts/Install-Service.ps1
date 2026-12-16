#requires -Version 7.2
#requires -RunAsAdministrator
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$name = 'DesktopCommanderLocal'
$published = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\publish'
$program = Join-Path $env:ProgramFiles $name
$data = Join-Path $env:ProgramData $name
$exe = Join-Path $program "$name.exe"
$sc = Join-Path $env:SystemRoot 'System32\sc.exe'

if (!(Test-Path -LiteralPath "$published\$name.exe")) { throw 'Run scripts\Build.ps1 before installation.' }
if ((Get-Service -Name $name -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $data)) {
    throw 'Service or installation directories already exist. Inspect them before installing.'
}
if (Get-NetTCPConnection -State Listen -LocalPort 9999 -ErrorAction SilentlyContinue) {
    throw 'Stop the existing listener on port 9999 before installing the service.'
}

# A virtual account has its own identity and no password to provision.
[void](New-Item -ItemType Directory -Path $program)
Copy-Item -Path "$published\*" -Destination $program -Recurse
& $sc create $name 'binPath=' ('"{0}" serve --service' -f $exe) 'obj=' "NT SERVICE\$name" 'start=' 'demand'
if ($LASTEXITCODE -ne 0) { throw 'Service registration failed.' }

$serviceSid = [Security.Principal.NTAccount]::new("NT SERVICE\$name").Translate([Security.Principal.SecurityIdentifier])
$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
$inheritance = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
foreach ($principal in 'S-1-5-18', 'S-1-5-32-544', $serviceSid.Value) {
    $rights = if ($principal -eq $serviceSid.Value) { 'ReadAndExecute' } else { 'FullControl' }
    $identity = [Security.Principal.SecurityIdentifier]::new($principal)
    $rule = [Security.AccessControl.FileSystemAccessRule]::new($identity, $rights, $inheritance, 'None', 'Allow')
    $acl.AddAccessRule($rule)
}
[void][IO.FileSystemAclExtensions]::CreateDirectory($acl, $data)
& $exe init --service
if ($LASTEXITCODE -ne 0) { throw 'Service credential initialization failed.' }
& $sc config $name 'start=' 'auto'
if ($LASTEXITCODE -ne 0) { throw 'Could not configure automatic startup.' }
Start-Service -Name $name
Write-Host "Service started with its own token and empty workspace list at $data\workspaces.json"
