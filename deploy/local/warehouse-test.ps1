$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$ingest = "http://localhost:8000/capture"
$tag = "wh" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$script:failed = 0
$script:passed = 0
$script:projectId = 0

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green; $script:passed++ } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

function New-Client {
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.CookieContainer = New-Object System.Net.CookieContainer
    return New-Object System.Net.Http.HttpClient($handler)
}

$owner = New-Client
$plain = New-Object System.Net.Http.HttpClient

function Send($client, [string]$method, [string]$path, [string]$body = $null, [hashtable]$headers = @{}) {
    if (-not $headers.ContainsKey("X-Project-Id") -and $script:projectId -gt 0) { $headers["X-Project-Id"] = "$script:projectId" }
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$api$path")
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $text; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}

function Json($value) { if ($null -eq $value -or $value -is [string]) { $value } else { ConvertTo-Json $value -Depth 12 -Compress } }

function Login($client, [string]$email, [string]$password) {
    return (Send $client POST "/auth/login" ('{"email":"' + $email + '","password":"' + $password + '"}')).Status
}

function Capture($events, [string]$publicKey) {
    $body = '{"api_key":"' + $publicKey + '","batch":[' + ($events -join ",") + ']}'
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, $ingest)
    $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "text/plain")
    return [int]$plain.SendAsync($req).Result.StatusCode
}

function Ev([string]$name, [string]$id, [string]$timestamp, [string]$eventId, [int]$value = 0) {
    return '{"event":"' + $name + '","distinct_id":"' + $id + '","event_id":"' + $eventId + '","timestamp":"' + $timestamp + '","properties":{"amount":' + $value + '}}'
}

function Identify([string]$id, [string]$timestamp) {
    return '{"event":"$identify","distinct_id":"' + $id + '","event_id":"identify-' + $tag + '","timestamp":"' + $timestamp + '","properties":{"$set":{"email":"warehouse-' + $tag + '@example.test"}}}'
}

function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep 2 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}

function ChQuery([string]$sql) {
    $uri = "http://127.0.0.1:8123/?database=analytics_sink&query=" + [uri]::EscapeDataString($sql)
    return (Invoke-WebRequest -UseBasicParsing -Headers @{ "X-ClickHouse-User" = "reapdeep"; "X-ClickHouse-Key" = $envValues.CLICKHOUSE_PASSWORD } -Uri $uri).Content.Trim()
}

function BqQuery([string]$sql) {
    $body = Json @{ query = $sql; useLegacySql = $false }
    return (Invoke-WebRequest -UseBasicParsing -Method Post -Uri "http://127.0.0.1:9050/bigquery/v2/projects/reapdeep-local/queries" -Body $body -ContentType "application/json").Content | ConvertFrom-Json
}

function BqCount([string]$sql) {
    $r = BqQuery $sql
    if ($r.rows -and $r.rows.Count -gt 0) { return [int]$r.rows[0].f[0].v }
    return 0
}

$started = $false
try {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $up = & docker compose --profile warehouse up -d clickhouse bigquery-emulator 2>&1 | Out-String
    $upCode = $LASTEXITCODE
    $ErrorActionPreference = $previous
    $started = $upCode -eq 0
    Check "warehouse containers start" $started
    $ready = WaitFor { try { (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:8123/ping" -TimeoutSec 3).StatusCode -eq 200 } catch { $false } } 90
    Check "clickhouse is ready" $ready
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $init = & docker compose --profile warehouse run --rm clickhouse-init 2>&1 | Out-String
    $initCode = $LASTEXITCODE
    $ErrorActionPreference = $previous
    Check "clickhouse database is initialised" ($initCode -eq 0)
    $bq = WaitFor { try { (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:9050/bigquery/v2/projects/reapdeep-local/datasets/analytics_sink" -TimeoutSec 3).StatusCode -eq 200 } catch { $false } } 60
    Check "bigquery emulator dataset is ready" $bq
    docker stats --no-stream --format "table {{.Name}}\t{{.MemUsage}}\t{{.MemPerc}}" reapdeep-clickhouse reapdeep-bigquery-emulator | Out-Host

    if ((Login $owner $envValues.ADMIN_EMAIL $envValues.ADMIN_PASSWORD) -ne 200) { throw "login failed (rate limited? wait a minute)" }
    $project = (Send $owner POST "/projects" (Json @{ name = "Warehouse $tag"; timezone = "Europe/Istanbul" }) @{ "X-Project-Id" = "1" }).Json
    $script:projectId = $project.id
    $publicKey = $project.public_key
    Check "fresh project created" ($script:projectId -gt 0 -and $publicKey)
    Start-Sleep -Seconds 35

    $distinct = "person-$tag"
    $today = (Get-Date).ToUniversalTime()
    $todayStamp = $today.AddMinutes(-10).ToString("yyyy-MM-ddTHH:mm:ssZ")
    $yesterdayStamp = $today.Date.AddDays(-1).AddHours(12).ToString("yyyy-MM-ddTHH:mm:ssZ")
    $todayDay = $today.ToString("yyyy-MM-dd")
    $yesterdayDay = $today.Date.AddDays(-1).ToString("yyyy-MM-dd")
    $event = "warehouse_$tag"
    $events = @(
        (Identify $distinct $todayStamp),
        (Ev $event $distinct $todayStamp "today-1-$tag" 1),
        (Ev $event $distinct $todayStamp "today-2-$tag" 2),
        (Ev $event $distinct $yesterdayStamp "yesterday-1-$tag" 3)
    )
    Check "events are ingested on two UTC days" ((Capture $events $publicKey) -eq 202)
    Check "events are queryable" (WaitFor { (Send $owner POST "/query/trends" (Json @{ series = @(@{ event = $event }) })).Json.results[0].total -ge 3 } 90)

    $clickhouse = (Send $owner POST "/destinations" (Json @{
        name = "ClickHouse $tag"; type = "clickhouse"; event_names = @();
        config = @{ url = "http://clickhouse:8123"; database = "analytics_sink"; table_prefix = "wh_"; backfill_days = 0 };
        secrets = @{ clickhouse_username = "reapdeep"; clickhouse_password = $envValues.CLICKHOUSE_PASSWORD }
    })).Json.destination
    Check "clickhouse destination created" ($clickhouse.id -gt 0)
    $bigquery = (Send $owner POST "/destinations" (Json @{
        name = "BigQuery $tag"; type = "bigquery"; event_names = @();
        config = @{ project_id = "reapdeep-local"; dataset = "analytics_sink"; table_prefix = "bq_"; endpoint = "http://bigquery-emulator:9050"; backfill_days = 0 }
    })).Json.destination
    Check "bigquery destination created" ($bigquery.id -gt 0)
    Check "clickhouse test passes" ((Send $owner POST "/destinations/$($clickhouse.id)/test").Json.delivered -eq $true)
    Check "bigquery test passes" ((Send $owner POST "/destinations/$($bigquery.id)/test").Json.delivered -eq $true)

    foreach ($destination in @($clickhouse, $bigquery)) {
        foreach ($day in @($todayDay, $yesterdayDay)) {
            Check "export accepted for $($destination.type) $day" ((Send $owner POST "/destinations/$($destination.id)/exports/$day").Status -eq 202)
        }
        Check "$($destination.type) exports finish" (WaitFor {
            $rows = @((Send $owner GET "/destinations/$($destination.id)/exports").Json.exports)
            $rows.Count -eq 2 -and @($rows | Where-Object { $_.status -eq "done" }).Count -eq 2
        } 180)
    }

    $chToday = [int](ChQuery "SELECT count() FROM analytics_sink.wh_events WHERE project_id = $script:projectId AND toYYYYMMDD(timestamp) = $($today.ToString('yyyyMMdd'))")
    $chYesterday = [int](ChQuery "SELECT count() FROM analytics_sink.wh_events WHERE project_id = $script:projectId AND toYYYYMMDD(timestamp) = $($today.Date.AddDays(-1).ToString('yyyyMMdd'))")
    $bqEvents = [char]96 + "reapdeep-local.analytics_sink.bq_events" + [char]96
    $bqPersons = [char]96 + "reapdeep-local.analytics_sink.bq_persons" + [char]96
    $bqToday = BqCount "SELECT count(*) AS c FROM $bqEvents WHERE project_id = $script:projectId AND DATE(timestamp) = '$todayDay'"
    $bqYesterday = BqCount "SELECT count(*) AS c FROM $bqEvents WHERE project_id = $script:projectId AND DATE(timestamp) = '$yesterdayDay'"
    Check "clickhouse row counts match the two days" ($chToday -ge 3 -and $chYesterday -ge 1)
    Check "bigquery row counts match the two days" ($bqToday -ge 3 -and $bqYesterday -ge 1)
    Check "clickhouse person snapshot has the distinct id" ((ChQuery "SELECT count() FROM analytics_sink.wh_persons WHERE project_id = $script:projectId AND has(distinct_ids, '$distinct')").Trim() -eq "1")
    Check "bigquery person snapshot has the distinct id" ((BqCount "SELECT count(*) AS c FROM $bqPersons WHERE project_id = $script:projectId AND '$distinct' IN UNNEST(distinct_ids)") -eq 1)
    $personId = (ChQuery "SELECT person_id FROM analytics_sink.wh_persons WHERE project_id = $script:projectId AND has(distinct_ids, '$distinct') LIMIT 1").Trim()
    Check "person id is available" ([bool]$personId)

    Check "rerun clickhouse today is accepted" ((Send $owner POST "/destinations/$($clickhouse.id)/exports/$todayDay").Status -eq 202)
    Check "rerun bigquery today is accepted" ((Send $owner POST "/destinations/$($bigquery.id)/exports/$todayDay").Status -eq 202)
    Check "rerun exports finish" (WaitFor {
        $a = @((Send $owner GET "/destinations/$($clickhouse.id)/exports").Json.exports)
        $b = @((Send $owner GET "/destinations/$($bigquery.id)/exports").Json.exports)
        @($a | Where-Object { $_.day -eq $todayDay -and $_.status -eq "done" }).Count -eq 1 -and @($b | Where-Object { $_.day -eq $todayDay -and $_.status -eq "done" }).Count -eq 1
    } 180)
    $chTodayAfter = [int](ChQuery "SELECT count() FROM analytics_sink.wh_events WHERE project_id = $script:projectId AND toYYYYMMDD(timestamp) = $($today.ToString('yyyyMMdd'))")
    $bqTodayAfter = BqCount "SELECT count(*) AS c FROM $bqEvents WHERE project_id = $script:projectId AND DATE(timestamp) = '$todayDay'"
    Check "clickhouse rerun is idempotent" ($chTodayAfter -eq $chToday)
    Check "bigquery rerun is idempotent" ($bqTodayAfter -eq $bqToday)

    Check "person deletion request is accepted" ((Send $owner POST "/deletion-requests" (Json @{ target_type = "person"; target_id = $personId })).Status -eq 202)
    Check "deletion job removes the events" (WaitFor { (Send $owner POST "/query/trends" (Json @{ series = @(@{ event = $event }) })).Json.results[0].total -eq 0 } 120)
    Check "deletion rerun clickhouse today is accepted" ((Send $owner POST "/destinations/$($clickhouse.id)/exports/$todayDay").Status -eq 202)
    Check "deletion rerun bigquery today is accepted" ((Send $owner POST "/destinations/$($bigquery.id)/exports/$todayDay").Status -eq 202)
    Check "deletion rerun finishes" (WaitFor {
        $a = @((Send $owner GET "/destinations/$($clickhouse.id)/exports").Json.exports)
        $b = @((Send $owner GET "/destinations/$($bigquery.id)/exports").Json.exports)
        @($a | Where-Object { $_.day -eq $todayDay -and $_.status -eq "done" }).Count -eq 1 -and @($b | Where-Object { $_.day -eq $todayDay -and $_.status -eq "done" }).Count -eq 1
    } 180)
    Check "clickhouse removes the deleted person" ((ChQuery "SELECT count() FROM analytics_sink.wh_persons WHERE project_id = $script:projectId AND has(distinct_ids, '$distinct')").Trim() -eq "0")
    Check "bigquery removes the deleted person" ((BqCount "SELECT count(*) AS c FROM $bqPersons WHERE project_id = $script:projectId AND '$distinct' IN UNNEST(distinct_ids)") -eq 0)
    Check "clickhouse removes the deleted events" ((ChQuery "SELECT count() FROM analytics_sink.wh_events WHERE project_id = $script:projectId AND event_id IN ('today-1-$tag', 'today-2-$tag')").Trim() -eq "0")
    Check "bigquery removes the deleted events" ((BqCount "SELECT count(*) AS c FROM $bqEvents WHERE project_id = $script:projectId AND event_id IN ('today-1-$tag', 'today-2-$tag')") -eq 0)

    $list = (Send $owner GET "/destinations").Text
    Check "warehouse secrets are never returned" (-not ($list -match [regex]::Escape($envValues.CLICKHOUSE_PASSWORD)))
    Check "clickhouse destination delete works" ((Send $owner DELETE "/destinations/$($clickhouse.id)").Status -eq 204)
    Check "bigquery destination delete works" ((Send $owner DELETE "/destinations/$($bigquery.id)").Status -eq 204)
    Check "project deletion works" ((Send $owner DELETE "/project" (Json @{ confirm = "Warehouse $tag" })).Status -eq 202)
}
catch {
    Write-Host "ERROR: $_" -ForegroundColor Red
    $script:failed++
}
finally {
    if ($started) {
        $previous = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        $null = & docker compose --profile warehouse rm -sf clickhouse bigquery-emulator 2>&1
        $ErrorActionPreference = $previous
    }
    if ($script:failed -eq 0) { Write-Host "`nPASSED: warehouse sync ($script:passed checks)" -ForegroundColor Green }
    else { Write-Host "`nFAILED: $script:failed check(s)" -ForegroundColor Red; exit 1 }
}
