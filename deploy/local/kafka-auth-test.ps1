param([switch]$SkipBuild)

$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")

$envValues = Initialize-LocalEnv
$password = $envValues.KAFKA_SASL_TEST_PASSWORD
$tag = "kt" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$prefix = "authtest-$tag."
$broker = "kafka-sasl:29094"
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

function Sasl([hashtable]$overrides = @{}) {
    $values = [ordered]@{
        "Kafka__BootstrapServers" = $broker
        "Kafka__SecurityProtocol" = "sasl_plaintext"
        "Kafka__SaslMechanism"    = "PLAIN"
        "Kafka__SaslUsername"     = "reapdeep"
        "Kafka__SaslPassword"     = $password
        "Kafka__TopicPrefix"      = $prefix
    }
    foreach ($k in $overrides.Keys) { $values[$k] = $overrides[$k] }
    $list = @()
    foreach ($k in $values.Keys) { $list += @("-e", "$k=$($values[$k])") }
    return $list
}

function KafkaCheck([hashtable]$overrides = @{}) {
    Invoke-Native (@("compose", "run", "--rm", "--no-deps") + (Sasl $overrides) + @("migrate", "kafka-check"))
}

$ingestion = "reapdeep-ingestion-sasl-$tag"
try {
    Write-Host "`n1) A Kafka broker that requires SASL"
    $up = Invoke-Native @("compose", "--profile", "kafka-sasl", "up", "-d", "kafka-sasl")
    if ($up.Code -ne 0) { throw "kafka-sasl did not start: $($up.Text)" }
    $deadline = (Get-Date).AddSeconds(120)
    do { Start-Sleep -Seconds 2; $health = (Invoke-Native @("inspect", "-f", "{{.State.Health.Status}}", "reapdeep-kafka-sasl")).Text.Trim() } until ($health -eq "healthy" -or (Get-Date) -gt $deadline)
    Check "the SASL broker is up" ($health -eq "healthy")
    if (-not $SkipBuild) {
        $build = Invoke-Native @("compose", "--profile", "app", "build", "migrate", "ingestion")
        Check "migrate and ingestion images build" ($build.Code -eq 0)
    }

    Write-Host "`n2) kafka-check with SASL credentials and a topic prefix"
    $first = KafkaCheck
    Write-Host ($first.Text -split "`n" | Where-Object { $_ -match "OK|FAIL|SKIP|PASSED|FAILED" } | ForEach-Object { "       $_" } | Out-String).TrimEnd()
    Check "kafka-check passes" ($first.Code -eq 0 -and $first.Text -match "PASSED: Kafka settings work")
    Check "the four topics are created with the prefix" ($first.Text -match [regex]::Escape("created $($prefix)events, $($prefix)person_updates, $($prefix)person_distinct_id_updates, $($prefix)events_dead_letter"))
    Check "a message makes the round trip through the SASL listener" ($first.Text -match "OK   round trip through $([regex]::Escape($prefix))kafka_check")
    Check "StarRocks loads it through a routine load with the same SASL settings" ($first.Text -match "OK   StarRocks reads the topic")
    $second = KafkaCheck
    Check "a second run finds the topics" ($second.Code -eq 0 -and $second.Text -match "OK   topics: all present")
    $leftover = Invoke-Native @("exec", "reapdeep-starrocks", "mysql", "-h127.0.0.1", "-P9030", "-uroot", "-N", "-e", "SHOW DATABASES LIKE 'reapdeep_kafka_check'")
    Check "the StarRocks probe database is dropped" ($leftover.Text.Trim() -eq "")

    Write-Host "`n3) Wrong settings fail with a clear message"
    $wrong = KafkaCheck @{ "Kafka__SaslPassword" = "wrong-$tag" }
    Check "a wrong password fails the check -> exit $($wrong.Code)" ($wrong.Code -ne 0 -and $wrong.Text -match "FAIL topics")
    $noUser = KafkaCheck @{ "Kafka__SaslUsername" = "" }
    Check "SASL without a username is refused before connecting" ($noUser.Code -ne 0 -and $noUser.Text -match "Kafka:SaslUsername and Kafka:SaslPassword are required")
    $noCreate = KafkaCheck @{ "Kafka__TopicPrefix" = "missing-$tag."; "Kafka__CreateTopics" = "false" }
    Check "with Kafka__CreateTopics=false missing topics are listed" ($noCreate.Code -ne 0 -and $noCreate.Text -match "Kafka topics are missing: missing-$tag\.events")

    Write-Host "`n4) Ingestion writes to the prefixed topic over SASL"
    $run = Invoke-Native (@("compose", "--profile", "app", "run", "-d", "--rm", "--no-deps", "--name", $ingestion, "-p", "127.0.0.1:8010:8000") + (Sasl) + @("ingestion"))
    Check "an ingestion container with SASL settings starts" ($run.Code -eq 0)
    $deadline = (Get-Date).AddSeconds(60)
    $healthy = $false
    do {
        Start-Sleep -Seconds 2
        try { $healthy = (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:8010/healthz" -TimeoutSec 3).StatusCode -eq 200 } catch { }
    } until ($healthy -or (Get-Date) -gt $deadline)
    Check "it reports healthy" $healthy
    $body = '{"api_key":"pk_dev_local","batch":[{"event":"sasl_probe","distinct_id":"' + $tag + '"}]}'
    $status = 0
    try { $status = (Invoke-WebRequest -UseBasicParsing -Method Post -Uri "http://127.0.0.1:8010/capture" -Body $body -ContentType "application/json").StatusCode } catch { $status = $_.Exception.Response.StatusCode.value__ }
    Check "capture -> 202" ($status -eq 202)
    $clientConfig = "security.protocol=SASL_PLAINTEXT`nsasl.mechanism=PLAIN`nsasl.jaas.config=org.apache.kafka.common.security.plain.PlainLoginModule required username=`"reapdeep`" password=`"$password`";`n"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($clientConfig))
    $consume = Invoke-Native @("exec", "reapdeep-kafka-sasl", "bash", "-c",
        "echo $encoded | base64 -d > /tmp/client-$tag.properties && /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server $broker --consumer.config /tmp/client-$tag.properties --topic $($prefix)events --from-beginning --max-messages 1 --timeout-ms 30000")
    Check "the event is in $($prefix)events on the SASL broker" ($consume.Text -match "sasl_probe" -and $consume.Text -match $tag)

    Write-Host "`n5) The local stack keeps its routine loads"
    $migrate = Invoke-Native @("compose", "run", "--rm", "--no-deps", "migrate")
    Check "migrations run with the default settings" ($migrate.Code -eq 0 -and $migrate.Text -match "Migrations are up to date")
    Check "existing routine loads are recorded, not altered or recreated" ($migrate.Text -notmatch "now connects to|created routine load")
    $recorded = Invoke-Native @("exec", "reapdeep-postgres", "psql", "-U", "reapdeep", "-d", "reapdeep", "-tAc", "SELECT count(*) FROM kafka_routine_loads")
    Check "their settings are remembered -> $($recorded.Text.Trim())" ($recorded.Text.Trim() -eq "3")
    $jobs = Invoke-Native @("exec", "reapdeep-starrocks", "mysql", "-h127.0.0.1", "-P9030", "-uroot", "-N", "-e", "SELECT count(*) FROM information_schema.routine_load_jobs WHERE DB_NAME = 'analytics' AND STATE = 'RUNNING'")
    Check "the three routine loads still run" ($jobs.Text.Trim() -eq "3")
}
finally {
    $null = Invoke-Native @("rm", "-f", $ingestion)
    $null = Invoke-Native @("compose", "--profile", "kafka-sasl", "rm", "-sfv", "kafka-sasl")
}

if ($script:failed -eq 0) { Write-Host "`nPASSED: all Kafka authentication checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $($script:failed) checks failed" -ForegroundColor Red; exit 1 }
