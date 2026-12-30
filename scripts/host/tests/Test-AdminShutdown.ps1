[CmdletBinding()]
param([ValidateRange(1,65535)][int]$AdminPort = 14958)

$ErrorActionPreference = 'Stop'
$cli = Join-Path $PSScriptRoot '../../camera-testbench.ps1'
$baseUrl = "http://127.0.0.1:$AdminPort"
$clients = [Collections.Generic.List[Net.Sockets.TcpClient]]::new()
$launch = & $cli start -AdminPort $AdminPort | ConvertFrom-Json
if (!$launch.runId) { throw 'Missing startup identity.' }
try {
    # 保持 32 个请求体未完成，验证满载时状态查询和停止仍可用。
    $request = "POST /cameras HTTP/1.1`r`nHost: 127.0.0.1:$AdminPort`r`nContent-Length: 256`r`n`r`n{"
    $bytes = [Text.Encoding]::ASCII.GetBytes($request)
    for ($i = 0; $i -lt 32; $i++) {
        $client = [Net.Sockets.TcpClient]::new('127.0.0.1', $AdminPort)
        $clients.Add($client)
        $client.GetStream().Write($bytes, 0, $bytes.Length)
    }
    Start-Sleep -Milliseconds 500
    $live = Invoke-RestMethod "$baseUrl/status" -TimeoutSec 3
    if ($live.runId -ne $launch.runId) { throw 'Unexpected host identity.' }
    try {
        $null = Invoke-RestMethod "$baseUrl/cameras" -TimeoutSec 3
        throw 'Expected 503 at capacity.'
    } catch [Net.WebException] {
        if ([int]$_.Exception.Response.StatusCode -ne 503) { throw }
    }
    $response = & $cli stop -AdminPort $AdminPort | ConvertFrom-Json
    if (!$response.ok) { throw 'Shutdown failed.' }
    'HTTP capacity and shutdown passed.'
} finally {
    foreach ($client in $clients) { $client.Dispose() }
    if (!$response.ok) {
        $current = & $cli status -AdminPort $AdminPort | ConvertFrom-Json
        if ($current.runId -eq $launch.runId) { & $cli stop -AdminPort $AdminPort }
    }
}
