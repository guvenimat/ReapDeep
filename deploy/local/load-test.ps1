param(
    [switch]$SkipIngest,
    [switch]$SkipSeed,
    [switch]$SkipBench,
    [switch]$SkipSetup,
    [switch]$KeepData,
    [switch]$CleanupOnly,
    [long]$Events = 100000000,
    [int]$Runs = 5,
    [string]$Scenarios = "",
    [int]$IngestRate = 0,
    [int]$IngestSeconds = 30,
    [int]$IngestBatch = 50,
    [switch]$Rich,
    [switch]$RichSkipSet,
    [switch]$RichSkipGroups
)
$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")

$envValues = Initialize-LocalEnv
$toolOut = Join-Path $env:TEMP "reapdeep-loadtest"
$resultsDir = Join-Path $PSScriptRoot "load-test-results"
New-Item -ItemType Directory -Force $resultsDir | Out-Null
$report = Join-Path $resultsDir ("report-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".md")
$apiBase = "http://localhost:8001/api/v1"

function Step($msg) { Write-Host "`n=== $msg ===" -ForegroundColor Cyan }
function RunTool([bool]$network, [object[]]$toolArgs) {
    $reportArg = if ($network) { "/results/" + (Split-Path $report -Leaf) } else { $report }
    Invoke-LoadTestTool -OutDir $toolOut -InNetwork $network -ToolArgs (@($toolArgs) + @("--report", $reportArg)) -Mounts @("${resultsDir}:/results")
}
function Tool { RunTool $inNetwork $args }
function ToolInNetwork { RunTool $true $args }
function Append([string]$text) { Add-Content -Path $report -Value $text -Encoding utf8 }

function Start-StatsSampler([string]$file) {
    docker stats --no-stream --format "{{.Name}},{{.CPUPerc}},{{.MemUsage}}" | Add-Content -Path $file
    Start-Job -ArgumentList $file -ScriptBlock {
        param($file)
        while ($true) {
            docker stats --no-stream --format "{{.Name}},{{.CPUPerc}},{{.MemUsage}}" | Add-Content -Path $file
            Start-Sleep -Milliseconds 500
        }
    }
}

function Stop-StatsSampler($job, [string]$file, [string]$title) {
    Stop-Job $job; Remove-Job $job
    if (-not (Test-Path $file)) { return }
    $toMiB = { param($s) $n = [double]($s -replace '[^0-9.]', ''); if ($s -match 'GiB') { $n * 1024 } elseif ($s -match 'KiB') { $n / 1024 } else { $n } }
    $rows = Get-Content $file | Where-Object { $_ -match '^reapdeep-' } | ForEach-Object {
        $name, $cpu, $mem = $_.Split(',')
        [pscustomobject]@{ Name = $name; Cpu = [double]($cpu -replace '[^0-9.]', ''); Mem = & $toMiB ($mem.Split('/')[0].Trim()) }
    }
    Append "`n#### Resource peaks during $title`n"
    Append "| Container | Peak CPU (100% = 1 core) | Peak memory |"
    Append "|---|---|---|"
    foreach ($g in ($rows | Group-Object Name | Sort-Object Name)) {
        if ($g.Name -notmatch 'ingestion|kafka$|starrocks$|query-api|person-worker|postgres') { continue }
        $cpu = ($g.Group | Measure-Object Cpu -Maximum).Maximum
        $mem = ($g.Group | Measure-Object Mem -Maximum).Maximum
        Append ("| {0} | {1:0}% | {2:0} MiB |" -f $g.Name, $cpu, $mem)
    }
    Remove-Item $file -ErrorAction SilentlyContinue
}

function Connect-PerfApi {
    $session = New-Object Microsoft.PowerShell.Commands.WebRequestSession
    $body = @{ email = $envValues.ADMIN_EMAIL; password = $envValues.ADMIN_PASSWORD } | ConvertTo-Json -Compress
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            $null = Invoke-RestMethod -Uri "$apiBase/auth/login" -Method Post -ContentType "application/json" -Body $body -WebSession $session
            return $session
        }
        catch {
            if ($attempt -eq 3) { throw }
            Start-Sleep -Seconds 5
        }
    }
}

function Invoke-PerfApi($session, [string]$method, [string]$path, $body = $null) {
    $params = @{ Uri = "$apiBase$path"; Method = $method; WebSession = $session; Headers = @{ "X-Project-Id" = "2" } }
    if ($null -ne $body) {
        $params.ContentType = "application/json"
        $params.Body = ($body | ConvertTo-Json -Depth 20 -Compress)
    }
    Invoke-RestMethod @params
}

function Set-PerfCurrency($session, [bool]$enabled) {
    $body = if ($enabled) {
        @{ base_currency = "EUR"; rates = @(@{ currency = "USD"; rate = 0.9 }, @{ currency = "GBP"; rate = 1.2 }) }
    }
    else {
        @{ base_currency = $null; rates = @() }
    }
    $null = Invoke-PerfApi $session "PUT" "/project/currency" $body
}

function Ensure-PerfExperiment($session) {
    $flags = (Invoke-PerfApi $session "GET" "/flags").flags
    $flag = $flags | Where-Object { $_.key -eq "perf_checkout" } | Select-Object -First 1
    if (-not $flag) {
        $flag = Invoke-PerfApi $session "POST" "/flags" @{
            key = "perf_checkout"; name = "Performance checkout"; enabled = $true; rollout_percentage = 100
            variants = @(@{ key = "control"; percentage = 50 }, @{ key = "test"; percentage = 50 })
        }
    }
    $experiments = (Invoke-PerfApi $session "GET" "/experiments").experiments
    $experiment = $experiments | Where-Object { $_.name -eq "Perf experiment" } | Select-Object -First 1
    if (-not $experiment) {
        $start = (Get-Date).ToUniversalTime().Date.AddDays(-29).ToString("yyyy-MM-dd")
        $experiment = Invoke-PerfApi $session "POST" "/experiments" @{
            name = "Perf experiment"; flag_id = $flag.id; control_variant = "control"
            metric = @{ kind = "conversion"; event = "purchase" }; start_date = $start
        }
    }
    if ($experiment.status -eq "draft") {
        $null = Invoke-PerfApi $session "POST" "/experiments/$($experiment.id)/start"
    }
}

function Ensure-PerfGroups($session) {
    $runTag = "pg" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $events = @()
    for ($i = 0; $i -lt 20; $i++) {
        $events += @{
            event = '$groupidentify'; distinct_id = "perf-group-$i"; event_id = "$runTag-$i"
            properties = @{ '$group_type' = "company"; '$group_key' = "c$i"; '$group_set' = @{ name = "Company $i"; plan = "enterprise" } }
        }
    }
    $body = @{ api_key = "pk_benchmark"; batch = $events } | ConvertTo-Json -Depth 20 -Compress
    $null = Invoke-RestMethod -Uri "http://localhost:8000/capture" -Method Post -ContentType "application/json" -Body $body
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        try {
            $null = Invoke-PerfApi $session "GET" "/groups/detail?type=company&key=c0"
            Start-Sleep -Seconds 6
            return
        }
        catch {
            Start-Sleep -Seconds 2
        }
    }
    throw "The company group was not ready within 60s"
}

Step "Building the load test tool"
$inNetwork = Build-LoadTestTool $toolOut
$pgHost, $srHost, $queryApi = if ($inNetwork) { "postgres", "starrocks", "http://query-api:8080" } else { "localhost", "localhost", "http://localhost:8001" }
$pg = "Host=$pgHost;Port=5432;Database=reapdeep;Username=reapdeep;Password=$($envValues.POSTGRES_PASSWORD)"
$sr = "Server=$srHost;Port=9030;User ID=root;Database=analytics;ConnectionReset=false"

if ($CleanupOnly) {
    Step "Removing load test data (projects 2 and 3)"
    Tool cleanup --sr $sr --pg $pg
    return
}

Step "Starting the stack"
& { $ErrorActionPreference = "Continue"; docker compose --profile app up -d --no-build 2>&1 | Out-Null }
if ($LASTEXITCODE -ne 0) { throw "docker compose up failed; build the missing service alone with: docker compose --profile app build <service>" }
$cpus = docker info --format "{{.NCPU}}"
$mem = [math]::Round([double](docker info --format "{{.MemTotal}}") / 1GB, 1)
Append "# ReapDeep load test - $(Get-Date -Format 'yyyy-MM-dd HH:mm')"
Append "`nSingle machine: load generator, ingestion, Kafka, StarRocks (allin1) and PostgreSQL share $cpus CPUs and $mem GB of Docker memory. Numbers show where the bottlenecks are, not production capacity."

$benchKey = "rk_bench_" + [guid]::NewGuid().ToString("N")
Tool setup --pg $pg --bench-key $benchKey

if (-not $SkipIngest) {
    Append "`nIngestion load runs from a container on the compose network (http://ingestion:8000). Running it from the Windows host adds the Docker Desktop port forwarder to every request, which alone produced 0.4-1.5 s p99 spikes."
    $runTag = "lt" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $ingestScenarios = if ($IngestRate -gt 0) {
        @(@{ Name = "$IngestRate/s custom $(if ($Rich) { 'rich' } else { 'old' }) payload, batch $IngestBatch"; Rate = $IngestRate; Seconds = $IngestSeconds; Batch = $IngestBatch; Marker = $true })
    }
    else {
        @(
            @{ Name = "10K/s small batches (10 events/request)"; Rate = 10000; Seconds = 30; Batch = 10; Marker = $false },
            @{ Name = "10K/s sustained (50 events/request)"; Rate = 10000; Seconds = 60; Batch = 50; Marker = $true },
            @{ Name = "50K/s peak (100 events/request)"; Rate = 50000; Seconds = 20; Batch = 100; Marker = $true }
        )
    }
    $ingestScenarios = @($ingestScenarios)
    $i = 0
    foreach ($s in $ingestScenarios) {
        $i++
        Step "Ingestion: $($s.Name)"
        $statsFile = Join-Path $env:TEMP "reapdeep-stats-$runTag-$i.csv"
        $job = Start-StatsSampler $statsFile
        $toolArgs = @("ingest", "--name", $s.Name, "--rate", $s.Rate, "--seconds", $s.Seconds, "--batch", $s.Batch, "--run-id", "$runTag-$i",
            "--url", "http://ingestion:8000/capture", "--sr", "Server=starrocks;Port=9030;User ID=root;Database=analytics;ConnectionReset=false")
        if ($s.Marker) { $toolArgs += "--marker" }
        if ($Rich) { $toolArgs += "--rich" }
        if ($RichSkipSet) { $toolArgs += "--rich-skip-set" }
        if ($RichSkipGroups) { $toolArgs += "--rich-skip-groups" }
        try { ToolInNetwork @toolArgs } finally { Stop-StatsSampler $job $statsFile $s.Name }
    }
}

if (-not $SkipSeed) {
    Step "Seeding $Events events into StarRocks (project 2)"
    Tool seed --sr $sr --pg $pg --events $Events
    Start-Sleep -Seconds 30
}

if (-not $SkipBench) {
    Step "Performance API setup (flag, experiment, group type)"
    $session = Connect-PerfApi
    Ensure-PerfExperiment $session
    $needsGroups = (-not $SkipSeed) -or [string]::IsNullOrWhiteSpace($Scenarios) -or $Scenarios -match '(?i)(^|,)\s*(groups|group-breakdown|g1|gb1)\s*(,|$)'
    if ($needsGroups) {
        try { $null = Invoke-PerfApi $session "GET" "/groups/detail?type=company&key=c0" }
        catch { Ensure-PerfGroups $session }
    }
    if (-not $SkipSetup) {
        Step "Cohorts (calculated by the person worker)"
        Tool cohorts --pg $pg
        Step "Recommendation models and item_id column vs JSON"
        Tool recommendations --sr $sr --pg $pg
    }
    $families = if ([string]::IsNullOrWhiteSpace($Scenarios)) {
        @("trends", "funnels", "events", "cohorts", "rfm", "lifecycle", "retention", "paths", "stickiness", "web", "heatmap", "groups", "experiments", "rfm-currency", "group-breakdown")
    }
    else {
        @($Scenarios.Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    }
    Step "Query benchmark (person worker stays running; its refresh noise is included)"
    foreach ($family in $families) {
        $currency = $family -in @("rfm-currency", "c1")
        if ($currency) { Set-PerfCurrency $session $true }
        $statsFile = Join-Path $env:TEMP "reapdeep-bench-$($family -replace '[^A-Za-z0-9_-]', '_').csv"
        $job = Start-StatsSampler $statsFile
        try {
            Tool bench --api $queryApi --key $benchKey --runs $Runs --scenarios $family
        }
        finally {
            Stop-StatsSampler $job $statsFile "query family $family"
            if ($currency) { Set-PerfCurrency $session $false }
        }
    }
    Step "Recommender latency (inside the compose network)"
    ToolInNetwork recommend-latency --url "http://recommender:8002" --key "pk_benchmark" --seconds 20 --concurrency 16
}

if (-not $KeepData) {
    Step "Removing load test data (projects 2 and 3)"
    Tool cleanup --sr $sr --pg $pg
}

Step "Report: $report"
