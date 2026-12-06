$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.IO.Compression

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$ingest = "http://localhost:8000/capture"
$tag = "ds" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$projectName = "Destinations $tag"
$port = 8898
$hookLog = Join-Path $env:TEMP "reapdeep-destinations-$tag.jsonl"
$hookUrl = "http://host.docker.internal:$port/hook"
$pauseUrl = "http://host.docker.internal:$port/pause"
$badUrl = "http://host.docker.internal:$port/bad"
$script:failed = 0
$script:passed = 0
$script:projectId = 0
$script:projectDeleted = $false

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
    $body = '{"email":"' + $email + '","password":"' + $password + '"}'
    return (Send $client POST "/auth/login" $body).Status
}

function Capture($events, [string]$publicKey) {
    $body = '{"api_key":"' + $publicKey + '","batch":[' + ($events -join ",") + ']}'
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, $ingest)
    $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "text/plain")
    $r = $plain.SendAsync($req).Result
    return [int]$r.StatusCode
}

function Ev([string]$name, [string]$id, [int]$value = 0) {
    return '{"event":"' + $name + '","distinct_id":"' + $id + '","properties":{"amount":' + $value + '}}'
}

function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep 2 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}

function Hooks([string]$path) {
    if (-not (Test-Path $hookLog)) { return @() }
    return @(Get-Content $hookLog | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object { $_.path -eq $path })
}

function Hmac([string]$secret, [string]$body) {
    $h = New-Object System.Security.Cryptography.HMACSHA256 (, [Text.Encoding]::UTF8.GetBytes($secret))
    -join ($h.ComputeHash([Text.Encoding]::UTF8.GetBytes($body)) | ForEach-Object { $_.ToString("x2") })
}

function Destination([string]$name, [string]$type, $config, $secrets = $null, $events = $null) {
    $body = @{ name = $name; type = $type; config = $config; event_names = $events }
    if ($null -ne $secrets) { $body.secrets = $secrets }
    $response = (Send $owner POST "/destinations" (Json $body)).Json
    $destination = $response.destination
    $destination | Add-Member -NotePropertyName webhook_secret -NotePropertyValue $response.webhook_secret -Force
    return $destination
}

$receiver = Start-Job -ArgumentList $port, $hookLog {
    param($port, $log)
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, $port)
    $listener.Start()
    $deadline = (Get-Date).AddMinutes(20)
    while ((Get-Date) -lt $deadline) {
        $task = $listener.AcceptTcpClientAsync()
        if (-not $task.Wait(1000)) { continue }
        $client = $task.Result
        try {
            $stream = $client.GetStream()
            $stream.ReadTimeout = 5000
            $buf = New-Object byte[] 65536
            $total = 0
            $headerEnd = -1
            do {
                $n = $stream.Read($buf, $total, $buf.Length - $total)
                $total += $n
                $text = [Text.Encoding]::UTF8.GetString($buf, 0, $total)
                $headerEnd = $text.IndexOf("`r`n`r`n")
            } while ($headerEnd -lt 0 -and $n -gt 0)
            $headers = $text.Substring(0, $headerEnd)
            $length = [int]([regex]::Match($headers, "(?im)^content-length:\s*(\d+)").Groups[1].Value)
            $bodyStart = [Text.Encoding]::UTF8.GetByteCount($text.Substring(0, $headerEnd + 4))
            while ($total - $bodyStart -lt $length) { $total += $stream.Read($buf, $total, $buf.Length - $total) }
            $body = [Text.Encoding]::UTF8.GetString($buf, $bodyStart, $length)
            $path = [regex]::Match($headers, "^POST (\S+)").Groups[1].Value
            $signature = [regex]::Match($headers, "(?im)^x-reapdeep-signature:\s*(\S+)").Groups[1].Value
            $delivery = [regex]::Match($headers, "(?im)^x-reapdeep-delivery:\s*(\S+)").Groups[1].Value
            $attempt = [regex]::Match($headers, "(?im)^x-reapdeep-attempt:\s*(\S+)").Groups[1].Value
            Add-Content -Path $log -Value (@{ path = $path; body = $body; signature = $signature; delivery = $delivery; attempt = $attempt } | ConvertTo-Json -Compress)
            $status = if ($path -eq "/bad") { "410 Gone" } else { "200 OK" }
            $resp = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 $status`r`nContent-Length: 2`r`nConnection: close`r`n`r`nok")
            $stream.Write($resp, 0, $resp.Length)
        }
        finally { $client.Close() }
    }
    $listener.Stop()
}

try {
    if ((Login $owner $envValues.ADMIN_EMAIL $envValues.ADMIN_PASSWORD) -ne 200) { throw "login failed (rate limited? wait a minute)" }
    $project = (Send $owner POST "/projects" (Json @{ name = $projectName; timezone = "Europe/Istanbul" }) @{ "X-Project-Id" = "1" }).Json
    $script:projectId = $project.id
    $publicKey = $project.public_key
    Check "fresh project created" ($script:projectId -gt 0 -and $publicKey)
    Start-Sleep -Seconds 35

    $memberEmail = "destination-member-$tag@example.com"
    $memberPassword = "destination-pass-$tag"
    $member = (Send $owner POST "/members" (Json @{ email = $memberEmail; name = "Destination member $tag"; password = $memberPassword; role = "member" })).Json
    $memberClient = New-Client
    Check "member can sign in" ((Login $memberClient $memberEmail $memberPassword) -eq 200)

    $event = "destinations_$tag"
    $hook = Destination "Webhook $tag" "webhook" @{ url = $hookUrl } $null @($event)
    Check "webhook destination created with a secret" ($hook.id -gt 0 -and $hook.webhook_secret -like "whsec_*" -and $hook.has_webhook_secret)
    $secret = $hook.webhook_secret

    Check "events are ingested" ((Capture @((Ev $event "u1_$tag" 10), (Ev "other_$tag" "u2_$tag" 20)) $publicKey) -eq 202)
    $ready = WaitFor { @((Hooks "/hook")).Count -ge 1 } 60
    $delivered = @(Hooks "/hook")[0]
    $body = if ($null -ne $delivered) { $delivered.body | ConvertFrom-Json } else { $null }
    Check "webhook received only the filtered event" ($ready -and $null -ne $body -and @($body.events).Count -eq 1 -and $body.events[0].event -eq $event)
    Check "webhook signature matches the secret" ($null -ne $delivered -and $delivered.signature -eq ("sha256=" + (Hmac $secret $delivered.body)))
    Check "delivery id is present and matches the destination" ($null -ne $delivered -and $delivered.delivery -match "^$($hook.id):\d+:\d+$")
    Check "event id is present" ($null -ne $body -and [bool]$body.events[0].event_id)

    $pause = Destination "Pause $tag" "webhook" @{ url = $pauseUrl } $null @("pause_$tag")
    Check "pause destination created" ($pause.id -gt 0)
    Check "pause destination starts" ((Capture @((Ev "pause_$tag" "p1_$tag")) $publicKey) -eq 202)
    $first = WaitFor { @((Hooks "/pause")).Count -ge 1 } 45
    Check "first pause event delivered" $first
    Check "destination paused" ((Send $owner POST "/destinations/$($pause.id)/pause").Json.status -eq "paused")
    Check "event while paused is ingested" ((Capture @((Ev "pause_$tag" "p2_$tag")) $publicKey) -eq 202)
    Start-Sleep -Seconds 8
    Check "nothing is delivered while paused" (@((Hooks "/pause")).Count -eq 1)
    Check "destination resumed" ((Send $owner POST "/destinations/$($pause.id)/resume").Json.status -eq "active")
    Check "paused event arrives after resume" (WaitFor { @((Hooks "/pause")).Count -ge 2 } 45)

    $bad = Destination "Bad $tag" "webhook" @{ url = $badUrl } $null @("bad_$tag")
    Check "bad destination created" ($bad.id -gt 0)
    Check "bad event ingested" ((Capture @((Ev "bad_$tag" "b1_$tag")) $publicKey) -eq 202)
    Check "bad webhook moves the destination to failing" (WaitFor { (Send $owner GET "/destinations/$($bad.id)").Json.status -eq "failing" } 45)
    Check "failing destination keeps the last error" ((Send $owner GET "/destinations/$($bad.id)").Json.last_error -match "410")

    $topic = "destinations-$tag"
    $topicResult = docker exec reapdeep-kafka /opt/kafka/bin/kafka-topics.sh --bootstrap-server kafka:29092 --create --if-not-exists --topic $topic --partitions 1 --replication-factor 1 2>&1
    Check "customer topic created" ($LASTEXITCODE -eq 0)
    $kafka = Destination "Kafka $tag" "kafka" @{ bootstrap_servers = "kafka:29092"; topic = $topic; security_protocol = "PLAINTEXT"; sasl_mechanism = "PLAIN" } @{}
    Check "kafka destination created" ($kafka.id -gt 0)
    $kafkaEvent = "kafka_$tag"
    Check "kafka event ingested" ((Capture @((Ev $kafkaEvent "k1_$tag" 30)) $publicKey) -eq 202)
    Check "kafka destination delivered" (WaitFor { (Send $owner GET "/destinations/$($kafka.id)").Json.delivered_events -ge 1 } 60)
    $consumed = (& cmd.exe /c "docker exec reapdeep-kafka /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server kafka:29092 --topic $topic --from-beginning --max-messages 1 --timeout-ms 30000 2>nul") -join "`n"
    Check "customer Kafka receives the event" ($consumed -match $kafkaEvent)
    Check "kafka test runs from the worker" ((Send $owner POST "/destinations/$($kafka.id)/test").Json.error -eq "Test queued")
    Check "kafka test result is stored" (WaitFor { $r = (Send $owner GET "/destinations/$($kafka.id)").Json; $r.last_test_result -and ($r.last_test_result | ConvertFrom-Json).delivered } 45)

    $bucket = "dest-bucket-$tag"
    $dockerArgs = @("run", "--rm", "--network", "reapdeep_default", "--memory", "256m", "-e", "AWS_ACCESS_KEY_ID=$($envValues.OBJECT_STORE_ACCESS_KEY)",
        "-e", "AWS_SECRET_ACCESS_KEY=$($envValues.OBJECT_STORE_SECRET_KEY)", "-e", "AWS_DEFAULT_REGION=us-east-1", "-e", "AWS_EC2_METADATA_DISABLED=true")
    $bucketResult = & docker @($dockerArgs + @("amazon/aws-cli:2.15.30", "--endpoint-url", "http://object-store:8333", "s3api", "create-bucket", "--bucket", $bucket)) 2>&1 | Out-String
    Check "customer bucket created by the script" ($LASTEXITCODE -eq 0 -or $bucketResult -match "BucketAlreadyOwnedByYou")
    $s3 = Destination "S3 $tag" "s3" @{ endpoint = "http://object-store:8333"; region = "us-east-1"; bucket = $bucket; prefix = "out"; force_path_style = $true; backfill_days = 0 } @{ access_key = $envValues.OBJECT_STORE_ACCESS_KEY; secret_key = $envValues.OBJECT_STORE_SECRET_KEY }
    Check "s3 destination created" ($s3.id -gt 0)
    $s3Event = "s3_$tag"
    Check "s3 events ingested" ((Capture @((Ev $s3Event "s1_$tag" 1), (Ev $s3Event "s2_$tag" 2), (Ev $s3Event "s3_$tag" 3)) $publicKey) -eq 202)
    Check "s3 events are queryable" (WaitFor { (Send $owner POST "/query/trends" (Json @{ series = @(@{ event = $s3Event }) })).Json.results[0].total -eq 3 } 60)
    $today = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd")
    Check "manual export accepted" ((Send $owner POST "/destinations/$($s3.id)/exports/$today").Status -eq 202)
    Check "export finishes" (WaitFor { $e = @((Send $owner GET "/destinations/$($s3.id)/exports").Json.exports); $e.Count -eq 1 -and $e[0].status -eq "done" -and $e[0].rows -eq 9 } 90)
    $export = @((Send $owner GET "/destinations/$($s3.id)/exports").Json.exports)[0]
    $tempDir = Join-Path $env:TEMP "reapdeep-export-$tag"
    New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
    $objectPath = Join-Path $tempDir "events.ndjson.gz"
    $downloadArgs = $dockerArgs + @("-v", "$($tempDir):/out", "amazon/aws-cli:2.15.30", "--endpoint-url", "http://object-store:8333",
        "s3api", "get-object", "--bucket", $bucket, "--key", $export.object_key, "/out/events.ndjson.gz")
    $null = & docker @downloadArgs 2>&1
    $bytes = if (Test-Path $objectPath) { [IO.File]::ReadAllBytes($objectPath) } else { @() }
    Check "export object is downloadable" ($LASTEXITCODE -eq 0 -and $bytes.Length -gt 2 -and $bytes[0] -eq 0x1f -and $bytes[1] -eq 0x8b)
    $gz = New-Object IO.Compression.GZipStream((New-Object IO.MemoryStream(,$bytes)), [IO.Compression.CompressionMode]::Decompress)
    $text = (New-Object IO.StreamReader($gz)).ReadToEnd()
    Check "export rows match the events" (@($text.Trim().Split("`n")).Count -eq 9)
    Check "export object key is stored" ([bool]$export.object_key)

    $list = (Send $owner GET "/destinations").Text
    $detail = (Send $owner GET "/destinations/$($s3.id)").Text
    Check "webhook secret is never returned by list or detail" (-not ($list -match [regex]::Escape($secret)) -and -not ($detail -match [regex]::Escape($secret)))
    Check "s3 secret is never returned" (-not ($list -match [regex]::Escape($envValues.OBJECT_STORE_SECRET_KEY)))
    Check "member can read destinations" ((Send $memberClient GET "/destinations" -headers @{ "X-Project-Id" = "$script:projectId" }).Status -eq 200)
    Check "member cannot write destinations" ((Send $memberClient POST "/destinations" (Json @{ name = "nope"; type = "webhook"; config = @{ url = $hookUrl } }) -headers @{ "X-Project-Id" = "$script:projectId" }).Status -eq 403)

    Check "destination delete works" ((Send $owner DELETE "/destinations/$($hook.id)").Status -eq 204)
    $delete = Send $owner DELETE "/project" (Json @{ confirm = $projectName })
    $script:projectDeleted = $delete.Status -eq 202
    Check "project deletion works" ($script:projectDeleted)
}
catch {
    Write-Host "ERROR: $_" -ForegroundColor Red
    Write-Host $_.InvocationInfo.PositionMessage -ForegroundColor Red
    $script:failed++
}
finally {
    if ($script:projectId -gt 0 -and -not $script:projectDeleted) {
        try { $null = Send $owner DELETE "/project" (Json @{ confirm = $projectName }) } catch { }
    }
    Stop-Job $receiver -ErrorAction SilentlyContinue | Out-Null
    Remove-Job $receiver -Force -ErrorAction SilentlyContinue | Out-Null
    if (Test-Path $hookLog) { Remove-Item $hookLog -Force -ErrorAction SilentlyContinue }
    if ($objectPath -and (Test-Path $objectPath)) { Remove-Item $objectPath -Force -ErrorAction SilentlyContinue }
    if ($script:failed -eq 0) { Write-Host "`nPASSED: destinations ($script:passed checks)" -ForegroundColor Green }
    else { Write-Host "`nFAILED: $script:failed check(s)" -ForegroundColor Red; exit 1 }
}
