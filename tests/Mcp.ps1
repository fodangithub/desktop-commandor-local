#requires -Version 7.2
# Local verification helpers. No secrets are printed or passed on the command line.
function Assert-Check([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw "Check failed: $Message" }
}

function Send-McpRequest {
    param(
        [string]$Body,
        [string]$Bearer = $script:credential,
        [string]$Method = 'POST',
        [hashtable]$Extra = @{},
        [string]$Suffix = ''
    )
    $headers = @{ Accept = 'application/json, text/event-stream'; 'MCP-Protocol-Version' = '2025-11-25' }
    if ($Bearer) { $headers.Authorization = "Bearer $Bearer" }
    foreach ($key in $Extra.Keys) { $headers[$key] = $Extra[$key] }
    $parameters = @{
        Uri = "$script:endpoint$Suffix"; Method = $Method; Headers = $headers
        NoProxy = $true; SkipHttpErrorCheck = $true; TimeoutSec = 10
    }
    if ($Body) {
        $parameters.ContentType = 'application/json; charset=utf-8'
        $parameters.Body = [Text.Encoding]::UTF8.GetBytes($Body)
    }
    Invoke-WebRequest @parameters
}

function Invoke-McpRequest([string]$MethodName, [hashtable]$Parameters) {
    $json = @{ jsonrpc = '2.0'; id = 1; method = $MethodName; params = $Parameters } |
        ConvertTo-Json -Depth 20 -Compress
    $response = Send-McpRequest -Body $json
    Assert-Check ($response.StatusCode -eq 200) "$MethodName returned HTTP $($response.StatusCode)"
    $raw = $response.Content
    if ($raw -is [byte[]]) { $raw = [Text.Encoding]::UTF8.GetString($raw) }
    if ($raw -match '(?m)^data: ?(.+)$') { $raw = $Matches[1] }
    $message = ConvertFrom-Json -InputObject $raw -Depth 30
    if ($message.error) { throw "MCP $MethodName failed with $($message.error.code)" }
    return $message.result
}

function Invoke-Tool([string]$Name, [hashtable]$Arguments = @{}, [switch]$Reject) {
    $result = Invoke-McpRequest 'tools/call' @{ name = $Name; arguments = $Arguments }
    if ($Reject) {
        Assert-Check ($result.isError -eq $true) "$Name should have been refused"
        return
    }
    if ($result.isError) { throw "$Name failed: $($result.content[0].text)" }
    return ConvertFrom-Json -InputObject $result.content[0].text -Depth 12
}

function Test-McpEndpoint {
    $init = Invoke-McpRequest 'initialize' @{
        protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'local-check'; version = '1.0' }
    }
    Assert-Check ($init.protocolVersion -eq '2025-11-25') 'MCP negotiation'
    $notice = Send-McpRequest -Body '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    Assert-Check ($notice.StatusCode -eq 202) 'initialized notification'
    $tools = (Invoke-McpRequest 'tools/list' @{}).tools
    $expected = @('list_workspaces','list_directory','read_file','search_files','create_directory','create_file',
                  'edit_file','move_file','start_command','list_jobs','read_job','cancel_job')
    Assert-Check (!(Compare-Object $expected $tools.name)) 'tool names and absence of delete or unrestricted shell tools'
    Write-Host "PASS  MCP handshake and $($tools.Count) tools"
}

function Wait-LocalJob([string]$JobId, [string]$Expected = 'succeeded') {
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    $offset = 0
    $output = [Text.StringBuilder]::new()
    do {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Job did not finish in time' }
        $snapshot = Invoke-Tool read_job @{ jobId = $JobId; offset = $offset }
        [void]$output.Append($snapshot.output)
        $offset = $snapshot.nextOffset
        if ($snapshot.status -eq 'running') { Start-Sleep -Milliseconds 150 }
    } while ($snapshot.status -eq 'running' -or $snapshot.hasMore)
    Assert-Check ($snapshot.status -eq $Expected) "Job ended $($snapshot.status). $output"
    if ($Expected -eq 'succeeded') { Assert-Check ($snapshot.exitCode -eq 0) 'command exit code' }
    return $output.ToString()
}
