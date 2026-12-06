param(
    [Parameter(Mandatory)][ValidateSet("start", "stop", "lag")][string]$Action,
    [Parameter(Mandatory)][string]$Name,
    [int]$LagTimeoutSeconds = 300
)
$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot

$stateDir = Join-Path $env:TEMP "reapdeep-pg-cpu"
$resultsDir = Join-Path $PSScriptRoot "load-test-results"
New-Item -ItemType Directory -Force $stateDir | Out-Null
New-Item -ItemType Directory -Force $resultsDir | Out-Null
$stateFile = Join-Path $stateDir "$Name.json"
$summaryFile = Join-Path $resultsDir "pg-cpu-summary.md"
$containers = @("postgres", "person-worker")

function Read-Cpu([string]$container) {
    $lines = docker exec "reapdeep-$container" cat /sys/fs/cgroup/cpu.stat
    if ($LASTEXITCODE -ne 0) { throw "Could not read cpu.stat from reapdeep-$container" }
    $usage = ($lines | Where-Object { $_ -match '^usage_usec\s+(\d+)' } | ForEach-Object { [long]($_ -replace '^usage_usec\s+', '') })
    if (-not $usage) { throw "usage_usec missing for reapdeep-$container" }
    return $usage
}

function Read-Stats {
    $xact = (docker exec reapdeep-postgres psql -U reapdeep -d reapdeep -tAc "SELECT xact_commit, xact_rollback FROM pg_stat_database WHERE datname = 'reapdeep'") -split '\|'
    $tables = @{}
    $rows = docker exec reapdeep-postgres psql -U reapdeep -d reapdeep -tAc "SELECT relname, n_tup_ins, n_tup_upd, n_tup_del FROM pg_stat_user_tables WHERE relname IN ('persons', 'person_distinct_ids', 'person_outbox') ORDER BY relname"
    foreach ($row in $rows) {
        if (-not $row) { continue }
        $relname, $ins, $upd, $del = $row -split '\|'
        $tables[$relname] = @{ ins = [long]$ins; upd = [long]$upd; del = [long]$del }
    }
    return @{ commit = [long]$xact[0]; rollback = [long]$xact[1]; tables = $tables }
}

function Append-Summary([string]$text) {
    Add-Content -Path $summaryFile -Value $text -Encoding utf8
}

if ($Action -eq "start") {
    $snapshot = @{
        wall_ms = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
        cpu = @{}
        stats = Read-Stats
    }
    foreach ($c in $containers) { $snapshot.cpu[$c] = Read-Cpu $c }
    $snapshot | ConvertTo-Json -Depth 6 | Set-Content -Path $stateFile -Encoding utf8
    Write-Host "start snapshot for $Name written to $stateFile"
    return
}

if ($Action -eq "stop") {
    if (-not (Test-Path $stateFile)) { throw "No start snapshot for $Name; run -Action start first" }
    $before = Get-Content $stateFile -Raw | ConvertFrom-Json
    $after = @{
        wall_ms = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
        cpu = @{}
        stats = Read-Stats
    }
    foreach ($c in $containers) { $after.cpu[$c] = Read-Cpu $c }

    $seconds = ($after.wall_ms - $before.wall_ms) / 1000.0
    if ($seconds -le 0) { throw "Non-positive measurement window" }
    $pgCores = ($after.cpu["postgres"] - [double]$before.cpu.postgres) / 1000000.0 / $seconds
    $pwCores = ($after.cpu["person-worker"] - [double]$before.cpu.'person-worker') / 1000000.0 / $seconds
    $commits = $after.stats.commit - [long]$before.stats.commit
    $rollbacks = $after.stats.rollback - [long]$before.stats.rollback

    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $row = [string]::Format($inv, "| {0} | {1:0.00} | {2:0.00} | {3:0} | {4:0.0} | {5:0} |", $Name, $pgCores, $pwCores, $commits, ($commits / $seconds), $rollbacks)
    foreach ($t in @("persons", "person_distinct_ids", "person_outbox")) {
        $b = $before.stats.tables.$t
        $a = $after.stats.tables.$t
        $d = if ($b -and $a) { @{ ins = $a.ins - $b.ins; upd = $a.upd - $b.upd; del = $a.del - $b.del } } else { @{ ins = 0; upd = 0; del = 0 } }
        $row += [string]::Format($inv, " ins={0} upd={1} del={2} |", $d.ins, $d.upd, $d.del)
    }
    if (-not (Test-Path $summaryFile)) {
        Append-Summary "# Person write load test samples`n"
        Append-Summary "| Run | Postgres cores | Person worker cores | Commits | Commits/s | Rollbacks | persons | person_distinct_ids | person_outbox |"
        Append-Summary "|---|---|---|---|---|---|---|---|---|"
    }
    Append-Summary $row
    Write-Host $row
    Write-Host ([string]::Format($inv, "window: {0:0.0}s", $seconds))
    return
}

if ($Action -eq "lag") {
    $started = [DateTimeOffset]::UtcNow
    $deadline = $started.AddSeconds($LagTimeoutSeconds)
    while ($true) {
        $lines = docker exec reapdeep-kafka /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:9092 --describe --group person-worker 2>$null
        if ($LASTEXITCODE -ne 0) { throw "Could not describe the person-worker group" }
        $lag = 0
        $partitions = 0
        foreach ($line in $lines) {
            $fields = $line -split '\s+'
            if ($fields.Count -ge 6 -and $fields[0] -eq 'person-worker' -and $fields[5] -match '^\d+$') {
                $lag += [long]$fields[5]
                $partitions++
            }
        }
        $elapsed = ([DateTimeOffset]::UtcNow - $started).TotalSeconds
        if ($partitions -gt 0 -and $lag -eq 0) {
            Write-Host ("lag reached 0 after {0:0.0}s" -f $elapsed)
            Append-Summary ("lag drain {0}: {1:0.0}s" -f $Name, $elapsed)
            return
        }
        if ([DateTimeOffset]::UtcNow -ge $deadline) { throw "Lag did not reach 0 within $LagTimeoutSeconds s (last total $lag)" }
        Start-Sleep -Seconds 2
    }
}
