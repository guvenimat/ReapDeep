$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")

$envValues = Initialize-LocalEnv
$postgresPassword = $envValues.POSTGRES_TLS_TEST_PASSWORD
$redisPassword = $envValues.REDIS_TLS_TEST_PASSWORD
$tag = "dt" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$ingestion = "reapdeep-ingestion-tls-$tag"
$tlsVolume = "reapdeep_tls-ca"
$script:failed = 0

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

function Invoke-Native([string[]]$arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $lines = @(& docker @arguments 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
    [pscustomobject]@{ Code = $code; Text = ($lines -join "`n") }
}

function Wait-Healthy([string]$name) {
    $deadline = (Get-Date).AddSeconds(120)
    $health = ""
    do {
        Start-Sleep -Seconds 2
        $health = (Invoke-Native @("inspect", "-f", "{{.State.Health.Status}}", $name)).Text.Trim()
    } until ($health -eq "healthy" -or (Get-Date) -gt $deadline)
    return $health
}

$postgresTls = "Host=postgres-tls;Database=reapdeep;Username=reapdeep;Password=$postgresPassword;SSL Mode=VerifyFull;Root Certificate=/tls/ca.crt"
$postgresPlain = "Host=postgres-tls;Database=reapdeep;Username=reapdeep;Password=$postgresPassword;SSL Mode=Disable"
$redisTls = "redis-tls:6380,ssl=true,sslHost=redis-tls,password=$redisPassword,abortConnect=false"

try {
    Write-Host "`n1) The tls-datastores profile"
    $null = Invoke-Native @("compose", "--profile", "tls-datastores", "rm", "-sfv", "tls-init", "postgres-tls", "redis-tls")
    $up = Invoke-Native @("compose", "--profile", "tls-datastores", "up", "-d", "tls-init", "postgres-tls", "redis-tls")
    Check "the profile starts" ($up.Code -eq 0)
    Check "postgres-tls is healthy" ((Wait-Healthy "reapdeep-postgres-tls") -eq "healthy")
    Check "redis-tls is healthy" ((Wait-Healthy "reapdeep-redis-tls") -eq "healthy")
    $volumes = (Invoke-Native @("volume", "ls", "--format", "{{.Name}}")).Text -split "`n"
    Check "the tls-ca volume exists ($tlsVolume)" ($volumes -contains $tlsVolume)

    Write-Host "`n2) Migrations over PostgreSQL TLS"
    $migrate = Invoke-Native @("compose", "run", "--rm", "--no-deps",
        "-e", "ConnectionStrings__Postgres=$postgresTls",
        "-e", "ConnectionStrings__StarRocksAdmin=",
        "-e", "Kafka__BootstrapServers=",
        "--volume", "$($tlsVolume):/tls:ro",
        "migrate")
    Write-Host ($migrate.Text -split "`n" | Where-Object { $_ -match "postgres:|Migrations|Migration failed" } | ForEach-Object { "       $_" } | Out-String).TrimEnd()
    Check "all PostgreSQL migrations apply over TLS" ($migrate.Code -eq 0 -and $migrate.Text -match "postgres: applied 0001_metadata" -and $migrate.Text -match "Migrations are up to date")

    Write-Host "`n3) A plaintext connection is refused without retrying"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $plain = Invoke-Native @("compose", "run", "--rm", "--no-deps",
        "-e", "ConnectionStrings__Postgres=$postgresPlain",
        "-e", "ConnectionStrings__StarRocksAdmin=",
        "-e", "Kafka__BootstrapServers=",
        "migrate")
    $watch.Stop()
    Check "the plaintext connection fails" ($plain.Code -ne 0 -and $plain.Text -match "no pg_hba.conf entry|28000")
    Check "it fails in under 30 s -> $([int]$watch.Elapsed.TotalSeconds) s" ($watch.Elapsed.TotalSeconds -lt 30)

    Write-Host "`n4) Ingestion over PostgreSQL and Redis TLS"
    $run = Invoke-Native @("compose", "--profile", "app", "run", "-d", "--rm", "--no-deps", "--name", $ingestion,
        "-p", "127.0.0.1:8011:8000",
        "--volume", "$($tlsVolume):/tls:ro",
        "-e", "ConnectionStrings__Postgres=$postgresTls",
        "-e", "ConnectionStrings__Redis=$redisTls",
        "-e", "Redis__CaFile=/tls/ca.crt",
        "ingestion")
    Check "the ingestion container starts" ($run.Code -eq 0)
    $deadline = (Get-Date).AddSeconds(60)
    $healthy = $false
    do {
        Start-Sleep -Seconds 2
        try { $healthy = (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:8011/healthz" -TimeoutSec 3).StatusCode -eq 200 } catch { }
    } until ($healthy -or (Get-Date) -gt $deadline)
    Check "it reports healthy (PostgreSQL TLS)" $healthy

    $body = '{"api_key":"pk_dev_local","batch":[{"event":"tls_probe","distinct_id":"' + $tag + '","event_id":"' + $tag + '"}]}'
    $first = 0
    try { $first = (Invoke-WebRequest -UseBasicParsing -Method Post -Uri "http://127.0.0.1:8011/capture" -Body $body -ContentType "application/json").StatusCode } catch { $first = $_.Exception.Response.StatusCode.value__ }
    $duplicates = -1
    try {
        $second = Invoke-WebRequest -UseBasicParsing -Method Post -Uri "http://127.0.0.1:8011/capture" -Body $body -ContentType "application/json"
        $duplicates = ($second.Content | ConvertFrom-Json).duplicates
    } catch { }
    Check "the first capture is accepted" ($first -eq 202)
    Check "the second identical event is a duplicate through Redis TLS" ($duplicates -eq 1)
}
finally {
    $null = Invoke-Native @("rm", "-f", $ingestion)
    $null = Invoke-Native @("compose", "--profile", "tls-datastores", "rm", "-sfv", "postgres-tls", "redis-tls", "tls-init")
    $null = Invoke-Native @("volume", "rm", "-f", $tlsVolume)
}

if ($script:failed -eq 0) { Write-Host "`nPASSED: all TLS datastore checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $($script:failed) checks failed" -ForegroundColor Red; exit 1 }
