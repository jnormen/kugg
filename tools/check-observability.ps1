# Run against this checkout's running AppHost. list_boards is read-only.
$ErrorActionPreference = 'Stop'
$appHost = Join-Path $PSScriptRoot '../src/Kugg.AppHost/Kugg.AppHost.csproj'
foreach ($resource in 'otel-collector', 'prometheus', 'grafana', 'kugg') {
    aspire wait $resource --apphost $appHost --non-interactive --timeout 90
    if ($LASTEXITCODE) { throw "Resource $resource is not healthy." }
}
$resources = (aspire describe --apphost $appHost --non-interactive --format Json | ConvertFrom-Json).resources
function Get-KuggLocalAddress([string] $name) {
    $item = $resources | Where-Object displayName -eq $name
    $uri = [uri]$item.urls[0].url
    if (!$uri.IsLoopback) { throw "Expected a local URL for $name." }
    return $uri.GetLeftPart('Authority')
}

$grafana = Get-KuggLocalAddress 'grafana'
$server = Get-KuggLocalAddress 'kugg'
$dashboard = Invoke-RestMethod "$grafana/api/dashboards/uid/kugg-factory"
if ($dashboard.meta.folderTitle -ne 'Kugg' -or !$dashboard.dashboard.panels) {
    throw 'The Kugg dashboard was not provisioned in the Kugg folder.'
}
$source = "$grafana/api/datasources/proxy/uid/kugg-prometheus"
function Get-KuggMetric([string] $expression) {
    $query = [uri]::EscapeDataString($expression)
    (Invoke-RestMethod "$source/api/v1/query?query=$query").data.result
}

# Verify the actual panel queries through Grafana with both board filters set to All.
foreach ($panel in $dashboard.dashboard.panels) {
    foreach ($target in $panel.targets) {
        $expression = $target.expr.Replace('$workspace', '.*').Replace('$board', '.*')
        $null = Get-KuggMetric $expression
    }
}

$calls = 'sum(kugg_mcp_calls{gen_ai_tool_name="list_boards",kugg_result="completed"}) or vector(0)'
$before = [double](Get-KuggMetric $calls).value[1]
$trace = [guid]::NewGuid().ToString('N')
$headers = @{ Accept = 'application/json, text/event-stream'; traceparent = "00-$trace-1234567890abcdef-01" }
$body = '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"list_boards","arguments":{}}}'
$null = Invoke-WebRequest "$server/mcp" -Method Post -ContentType 'application/json' -Headers $headers -Body $body

# Resource readiness doesn't imply that both batched exports have arrived.
$timeout = [datetime]::UtcNow.AddSeconds(40)
do {
    Start-Sleep -Seconds 2
    $after = [double](Get-KuggMetric $calls).value[1]
    $spans = aspire otel spans kugg --apphost $appHost --non-interactive --format Json --limit 100 | ConvertFrom-Json
    $tool = $spans | Where-Object { $_.traceId -eq $trace -and $_.name -eq 'tools/call list_boards' }
    if ($tool -and $after -gt $before) {
        Write-Output "Aspire received trace $trace. Grafana read $after successful list_boards calls from Prometheus."
        return
    }
} while ([datetime]::UtcNow -lt $timeout)
throw "Missing export for trace $trace. Aspire span found $([bool]$tool). Prometheus count changed from $before to $after."
