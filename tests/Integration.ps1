#requires -Version 7.2
[CmdletBinding()]
param([string]$Exe = (Join-Path $PSScriptRoot '..\artifacts\publish\DesktopCommanderLocal.exe'))
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Mcp.ps1')

$Exe = (Resolve-Path -LiteralPath $Exe).Path
$root = Split-Path -Parent $PSScriptRoot
$artifacts = [IO.Path]::GetFullPath((Join-Path $root 'artifacts'))
$run = Join-Path $artifacts ('check-' + [guid]::NewGuid().ToString('N'))
$data = Join-Path $run 'private'
$project = Join-Path $run 'demo'
$junction = Join-Path $project 'shortcut'
$other = Join-Path $run 'outside'
$script:serverProcess = $null
$script:credential = ''
$local = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$local.Start()
$port = $local.LocalEndpoint.Port
$local.Stop()
$script:endpoint = "http://127.0.0.1:$port/mcp"

function Start-TestInstance {
    $script:serverProcess = Start-Process -FilePath $Exe -ArgumentList @('serve','--data',('"{0}"' -f $data),'--port',$port) -PassThru -WindowStyle Hidden -RedirectStandardOutput "$run\stdout.log" -RedirectStandardError "$run\stderr.log"
    $timeout = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if ($script:serverProcess.HasExited) { throw "Startup failed: $(Get-Content -LiteralPath "$run\stderr.log")" }
        try {
            $reply = Send-McpRequest -Bearer '' -Body '{}'
            if ($reply.StatusCode -eq 401) { return }
        } catch [Net.Http.HttpRequestException] { }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $timeout)
    throw "Server did not become ready"
}

function Stop-TestInstance {
    if ($null -ne $script:serverProcess -and !$script:serverProcess.HasExited) {
        & $Exe stop --port $port
        if (!$script:serverProcess.WaitForExit(8000)) {
            $script:serverProcess.Kill($true)
            throw 'Test server did not shut down cleanly'
        }
        Assert-Check ($script:serverProcess.ExitCode -eq 0) 'server exit code'
    }
}

try {
    [void](New-Item -ItemType Directory -Path $project, $other)
    foreach ($pattern in '*.cs','*.csproj','packages.lock.json') {
        Copy-Item -Path (Join-Path $root "demo\$pattern") -Destination $project
    }
    & dotnet restore "$project\Calculator.Tests.csproj" --locked-mode --verbosity quiet
    Assert-Check ($LASTEXITCODE -eq 0) 'restore isolated demo'
    & $Exe init --data $data | Out-Null
    Assert-Check ($LASTEXITCODE -eq 0) 'init'
    $script:credential = & $Exe token show --data $data
    Assert-Check ($script:credential.Length -eq 43) '256-bit token'
    & $Exe init --data $data | Out-Null
    Assert-Check ((& $Exe token show --data $data) -ceq $script:credential) 'repeat init preserves the token'
    $proxyHost = 'machine.example.invalid'
    $proxyHeaders = @{ Host = $proxyHost }
    $listToolsBody = '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}'
    Start-TestInstance
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra $proxyHeaders).StatusCode -eq 403) 'proxy not trusted by default'
    foreach ($method in 'GET','POST','DELETE','OPTIONS') {
        Assert-Check ((Send-McpRequest -Bearer '' -Method $method).StatusCode -eq 401) "unauthenticated $method"
    }
    Assert-Check ((Send-McpRequest -Bearer ('a' * 43) -Body 'invalid').StatusCode -eq 401) 'invalid bearer before parsing'
    Assert-Check ((Send-McpRequest -Body '{}' -Bearer '' -Suffix '?token=example').StatusCode -eq 401) 'no URL credentials'
    Assert-Check ((Send-McpRequest -Body '{}' -Extra @{ Origin = 'https://untrusted.invalid' }).StatusCode -eq 403) 'origin check'
    Assert-Check ((Send-McpRequest -Body '{}' -Extra @{ Host = 'untrusted.invalid' }).StatusCode -eq 403) 'host check'
    & $Exe token rotate --data $data | Out-Null
    Assert-Check ((Send-McpRequest -Body '{}').StatusCode -eq 401) 'revocation without restart'
    $script:credential = & $Exe token show --data $data
    Write-Host 'PASS  Authentication, rotation, Host and Origin checks'
    Test-McpEndpoint
    Assert-Check ((Invoke-Tool list_workspaces).workspaces.Count -eq 0) 'empty default'
    Invoke-Tool read_file @{ workspace = 'demo'; path = 'Calculator.cs' } -Reject
    Invoke-Tool start_command @{ workspace = 'demo'; command = 'build' } -Reject
    Stop-TestInstance
    Write-Host 'PASS  Empty configuration denies files and commands'

    Set-Content -LiteralPath "$data\proxy-host.txt" -Value $proxyHost -Encoding utf8
    Start-TestInstance
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra $proxyHeaders).StatusCode -eq 200) 'approved proxy without Origin'
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra @{ Host = "$($proxyHost):443"; Origin = "https://$proxyHost" }).StatusCode -eq 200) 'approved proxy with HTTPS origin and default port'
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra $proxyHeaders -Bearer '').StatusCode -eq 401) 'proxy requires bearer'
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra $proxyHeaders -Bearer ('z' * 43)).StatusCode -eq 401) 'proxy refuses wrong bearer'
    foreach ($rejected in @(
        @{ Host = "x.$proxyHost" }, @{ Host = "$proxyHost.other.invalid" }, @{ Host = "$($proxyHost):8443" },
        @{ Host = $proxyHost; Origin = "http://$proxyHost" }, @{ Host = $proxyHost; Origin = 'https://other.invalid' },
        @{ Host = $proxyHost; Origin = 'null' }, @{ Host = 'untrusted.invalid'; 'X-Forwarded-Host' = $proxyHost }
    )) {
        Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra $rejected).StatusCode -eq 403) 'untrusted host or origin with valid bearer'
    }
    $second = 'second.example.invalid'
    $third = 'third.example.invalid'
    $originalPid = $script:serverProcess.Id
    Assert-Check ((& $Exe hosts list --data $data) -ceq $proxyHost) 'read existing single-host file'
    & $Exe hosts add $second $second.ToUpperInvariant() --data $data | Out-Null
    Assert-Check ($LASTEXITCODE -eq 0) 'CLI hosts add'
    $saved = @(& $Exe hosts list --data $data)
    Assert-Check (($saved -join ',') -ceq "$proxyHost,$second") 'normalized unique hostnames'
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra @{ Host = $second; Origin = "https://$($second):443" }).StatusCode -eq 200) 'second host works live'
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra @{ Host = $second; Origin = "https://$proxyHost" }).StatusCode -eq 403) 'different trusted host cannot supply origin'
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra @{ Host = $second } -Bearer '').StatusCode -eq 401) 'all hosts require a token'
    foreach ($bad in '*.example.invalid','bad.invalid/mcp','https://example.invalid','pc.example.invalid:8080','127.0.0.1','-bad.example','a..example') {
        & $Exe hosts set $third $bad --data $data 2>$null | Out-Null
        Assert-Check ($LASTEXITCODE -ne 0) 'reject invalid hostname'
    }
    Assert-Check (((& $Exe hosts list --data $data) -join ',') -ceq "$proxyHost,$second") 'reject entire invalid change'
    & $Exe hosts remove $proxyHost.ToUpperInvariant() --data $data | Out-Null
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra $proxyHeaders).StatusCode -eq 403) 'removing a host immediately revokes access'
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra @{ Host = $second }).StatusCode -eq 200) 'remaining host still works'
    & $Exe hosts set $proxyHost $third --data $data | Out-Null
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra @{ Host = $second }).StatusCode -eq 403) 'set replaces hosts'
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra @{ Host = $third }).StatusCode -eq 200) 'new hostname after set'
    Set-Content -LiteralPath "$data\proxy-host.txt" -Value @($third,'*') -Encoding utf8
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra @{ Host = $third }).StatusCode -eq 403) 'invalid policy fails closed for proxy hosts'
    & $Exe hosts clear --data $data | Out-Null
    Assert-Check ((Send-McpRequest -Body $listToolsBody -Extra $proxyHeaders).StatusCode -eq 403) 'clear removes all proxy hosts'
    Assert-Check (!$script:serverProcess.HasExited -and $script:serverProcess.Id -eq $originalPid) 'hot updates preserve server process'
    Test-McpEndpoint
    Stop-TestInstance
    Write-Host 'PASS  Live CLI host list, exact HTTPS origin per host, invalid input rejection, and local fallback'

    $policy = @{ workspaces = @(
        @{ name = 'demo'; path = $project; commands = @('diagnostics','build','test') }
        @{ name = 'limited'; path = $other }
    ) }
    $policy | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$data\workspaces.json" -Encoding utf8
    Set-Content -LiteralPath "$other\hidden.txt" -Value 'outside'
    [void](New-Item -ItemType Junction -Path $junction -Target $other)
    [void](New-Item -ItemType HardLink -Path "$project\hard-link.txt" -Target "$other\hidden.txt")
    Start-TestInstance
    Assert-Check ((Invoke-Tool list_workspaces).workspaces.Count -eq 2) 'workspace aliases'
    foreach ($path in '../outside/hidden.txt','..\private\token.dpapi','C:\Windows\win.ini','\\server\share\file',
            'shortcut/hidden.txt','hard-link.txt','Calculator.cs:stream','.git/config','nul.txt','.. /outside/file') {
        Invoke-Tool read_file @{ workspace = 'demo'; path = $path } -Reject
    }
    Invoke-Tool create_file @{ workspace = 'demo'; path = 'shortcut/escape.txt'; content = 'x' } -Reject
    Assert-Check (!(Test-Path -LiteralPath "$other\escape.txt")) 'no writes through junction'
    Invoke-Tool start_command @{ workspace = 'limited'; command = 'test' } -Reject
    Invoke-Tool start_command @{ workspace = 'demo'; command = 'test --extra' } -Reject
    Invoke-Tool start_command @{ workspace = 'demo'; command = 'build'; args = @('extra') } -Reject
    Write-Host 'PASS  Workspace boundaries, links, reserved paths and command allowlists'

    $null = Invoke-Tool create_directory @{ workspace = 'demo'; path = 'notes' }
    $new = Invoke-Tool create_file @{ workspace = 'demo'; path = 'notes/new.txt'; content = 'hello 世界' }
    $read = Invoke-Tool read_file @{ workspace = 'demo'; path = 'notes/new.txt' }
    Assert-Check ($read.content -ceq 'hello 世界' -and $read.version -eq $new.version) 'text round trip'
    Invoke-Tool create_file @{ workspace = 'demo'; path = 'notes/new.txt'; content = 'overwritten' } -Reject
    $edit = Invoke-Tool edit_file @{ workspace = 'demo'; path = 'notes/new.txt'; content = 'changed'; expectedVersion = $read.version }
    Invoke-Tool edit_file @{ workspace = 'demo'; path = 'notes/new.txt'; content = 'stale'; expectedVersion = $read.version } -Reject
    Invoke-Tool move_file @{ workspace = 'demo'; path = 'notes/new.txt'; destination = 'Calculator.cs'; expectedVersion = $edit.version } -Reject
    Invoke-Tool move_file @{ workspace = 'demo'; path = 'notes/new.txt'; destination = 'notes/renamed.txt'; expectedVersion = $read.version } -Reject
    $null = Invoke-Tool move_file @{ workspace = 'demo'; path = 'notes/new.txt'; destination = 'notes/renamed.txt'; expectedVersion = $edit.version }
    $entries = (Invoke-Tool list_directory @{ workspace = 'demo'; path = 'notes' }).entries
    Assert-Check ($entries.Count -eq 1 -and $entries[0].path -eq 'notes/renamed.txt') 'directory listing and move'
    $matchesFound = (Invoke-Tool search_files @{ workspace = 'demo'; query = 'chAnGeD'; path = 'notes' }).matches
    Assert-Check ($matchesFound[0].line -eq 1 -and $matchesFound[0].text -eq 'changed') 'literal search'
    Write-Host 'PASS  File operations, Unicode, version conflicts and no overwrite'

    $diagnostics = Invoke-Tool start_command @{ workspace = 'demo'; command = 'diagnostics' }
    Assert-Check ((Wait-LocalJob $diagnostics.jobId) -match 'PowerShell') 'diagnostic output'
    $cancel = Invoke-Tool start_command @{ workspace = 'demo'; command = 'test' }
    $null = Invoke-Tool cancel_job @{ jobId = $cancel.jobId }
    $null = Wait-LocalJob $cancel.jobId 'cancelled'
    Invoke-Tool cancel_job @{ jobId = 'unknown' } -Reject
    Assert-Check ((Invoke-Tool list_jobs).jobs.Count -eq 2) 'list jobs'
    Write-Host 'PASS  Diagnostic output, job history and cancellation'
    $src = Invoke-Tool read_file @{ workspace = 'demo'; path = 'Calculator.cs' }
    $bad = Invoke-Tool edit_file @{ workspace = 'demo'; path = 'Calculator.cs'; content = $src.content.Replace('left + right','left - right'); expectedVersion = $src.version }
    $failing = Invoke-Tool start_command @{ workspace = 'demo'; command = 'test' }
    Assert-Check ((Wait-LocalJob $failing.jobId 'failed') -match 'AddsTwoNumbers') 'test failure output'
    $null = Invoke-Tool edit_file @{ workspace = 'demo'; path = 'Calculator.cs'; content = $src.content; expectedVersion = $bad.version }
    $build = Invoke-Tool start_command @{ workspace = 'demo'; command = 'build' }
    $null = Wait-LocalJob $build.jobId
    $test = Invoke-Tool start_command @{ workspace = 'demo'; command = 'test' }
    Assert-Check ((Wait-LocalJob $test.jobId) -match 'Passed') 'successful test output'
    Write-Host 'PASS  Edited demo, observed a failing test, repaired, built and tested over MCP'
    Stop-TestInstance
    $logs = Get-Content -LiteralPath "$run\stdout.log","$run\stderr.log" -Raw
    Assert-Check (!(($logs -join '') -cmatch [regex]::Escape($script:credential))) 'credential absent from logs'
    Write-Host 'PASS  Clean shutdown and credential log check'
} finally {
    Stop-TestInstance
    if (Test-Path -LiteralPath $junction) { [IO.Directory]::Delete($junction) }
    if (Test-Path -LiteralPath $run) {
        $resolved = (Resolve-Path -LiteralPath $run).Path
        if ((Split-Path -Parent $resolved) -eq $artifacts -and (Split-Path -Leaf $resolved) -match '^check-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
