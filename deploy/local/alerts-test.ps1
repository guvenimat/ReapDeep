$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$readKey = $envValues.READ_API_KEY
$api = "http://localhost:8001/api/v1"
$tag = "al" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$ev = "alert_$tag"
$port = 8899
$hookLog = Join-Path $env:TEMP "reapdeep-hooks-$tag.jsonl"
$hookUrl = "http://host.docker.internal:$port/hook"
$script:failed = 0
$alertProviderChanged = $false
$beforeAlertProviderChoice = $null

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.CookieContainer = New-Object System.Net.CookieContainer
$session = New-Object System.Net.Http.HttpClient($handler)
$plain = New-Object System.Net.Http.HttpClient

function Send($client, [string]$method, [string]$path, [string]$body = $null, [hashtable]$headers = @{}) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$api$path")
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function Json($value) { if ($null -eq $value -or $value -is [string]) { $value } else { ConvertTo-Json $value -Depth 12 -Compress } }
function S([string]$method, [string]$path, $body = $null) { Send $session $method $path (Json $body) @{ "X-Project-Id" = "1" } }
function K([string]$method, [string]$path) { Send $plain $method $path $null @{ Authorization = "Bearer $readKey" } }
function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep 2 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}
function Hooks([string]$path = "/hook") { if (Test-Path $hookLog) { @(Get-Content $hookLog | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object { $_.path -eq $path }) } else { @() } }
function Hmac([string]$secret, [string]$body) {
    $h = New-Object System.Security.Cryptography.HMACSHA256 (, [Text.Encoding]::UTF8.GetBytes($secret))
    -join ($h.ComputeHash([Text.Encoding]::UTF8.GetBytes($body)) | ForEach-Object { $_.ToString("x2") })
}

$receiver = Start-Job -ArgumentList $port, $hookLog {
    param($port, $log)
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, $port)
    $listener.Start()
    $deadline = (Get-Date).AddMinutes(5)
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
            $signature = [regex]::Match($headers, "(?im)^x-reapdeep-signature:\s*(\S+)").Groups[1].Value
            $delivery = [regex]::Match($headers, "(?im)^x-reapdeep-delivery:\s*(\S+)").Groups[1].Value
            $attempt = [regex]::Match($headers, "(?im)^x-reapdeep-attempt:\s*(\S+)").Groups[1].Value
            $path = [regex]::Match($headers, "^POST (\S+)").Groups[1].Value
            $seen = if (Test-Path $log) { @(Get-Content $log | Where-Object { $_ -match [regex]::Escape("`"path`":`"$path`"") }).Count } else { 0 }
            Add-Content -Path $log -Value (@{ signature = $signature; body = $body; path = $path; delivery = $delivery; attempt = $attempt } | ConvertTo-Json -Compress)
            $status = if ($path -eq "/flaky" -and $seen -lt 2) { "503 Service Unavailable" } elseif ($path -eq "/gone") { "410 Gone" } else { "200 OK" }
            $resp = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 $status`r`nContent-Length: 2`r`nConnection: close`r`n`r`nok")
            $stream.Write($resp, 0, $resp.Length)
        }
        finally { $client.Close() }
    }
    $listener.Stop()
}

try {
    $login = '{"email":"' + $envValues.ADMIN_EMAIL + '","password":"' + $envValues.ADMIN_PASSWORD + '"}'
    if ((Send $session POST "/auth/login" $login).Status -ne 200) { throw "login failed (rate limited? wait a minute)" }

    Write-Host "`n1) Test data (tag: $tag)"
    $batch = '{"api_key":"pk_dev_local","batch":[' + ((1..3 | ForEach-Object { '{"event":"' + $ev + '","distinct_id":"u' + $_ + '_' + $tag + '","properties":{"amount":' + ($_ * 10) + '}}' }) -join ",") + ']}'
    $r = $plain.PostAsync("http://localhost:8000/capture", (New-Object System.Net.Http.StringContent($batch, [Text.Encoding]::UTF8, "text/plain"))).Result
    if ([int]$r.StatusCode -ne 202) { throw "capture failed" }
    $ready = WaitFor { (S POST "/query/trends" @{ series = @(@{ event = $ev }) }).Json.results[0].total -eq 3 } 60
    Check "3 events ingested" $ready
    $insight = (S POST "/insights" @{ name = "Alert source $tag"; kind = "trends"; query = @{ series = @(@{ event = $ev; metric = "total" }); filters = @(); deduplicate = $false; chart = "line" } }).Json
    $sumInsight = (S POST "/insights" @{ name = "Alert sum $tag"; kind = "trends"; query = @{ series = @(@{ event = $ev; metric = "sum"; property = "amount" }, @{ event = $ev; metric = "unique_users" }); formula = "A / B" } }).Json
    $broken = (S POST "/insights" @{ name = "Broken $tag"; kind = "trends"; query = @{ series = @(@{ event = $ev; metric = "avg" }) } }).Json
    $funnel = (S POST "/insights" @{ name = "Funnel $tag"; kind = "funnels"; query = @{ steps = @("a", "b") } }).Json
    $rfmInsight = (S POST "/insights" @{ name = "RFM $tag"; kind = "rfm"; query = @{ window_days = 365; purchase_event = $ev; amount_property = "amount" } }).Json

    Write-Host "`n2) Validation and access"
    $base = @{ name = "Volume $tag"; insight_id = $insight.id; condition = "above"; threshold = 2; window = "day"; webhook_url = $hookUrl }
    function With($patch) { $b = $base.Clone(); foreach ($k in $patch.Keys) { $b[$k] = $patch[$k] }; $b }
    Check "ftp webhook -> 400" ((S POST "/alerts" (With @{ webhook_url = "ftp://example.com/x" })).Status -eq 400)
    Check "webhook with credentials -> 400" ((S POST "/alerts" (With @{ webhook_url = "http://user:pw@example.com/x" })).Status -eq 400)
    $funnelAlert = S POST "/alerts" (With @{ name = "Funnel alert $tag"; insight_id = $funnel.id; metric = "funnel_conversion"; threshold = 0; enabled = $false })
    Check "funnel insight -> 201 with the overall conversion metric" ($funnelAlert.Status -eq 201 -and $funnelAlert.Json.metric -eq "funnel_conversion")
    $funnelCheck = (S POST "/alerts/$($funnelAlert.Json.id)/check").Json
    Check "a funnel alert evaluates the overall conversion -> $($funnelCheck.value)" ($funnelCheck.state -eq "ok" -and $funnelCheck.value -eq 0)
    $rfmAlert = S POST "/alerts" (With @{ name = "RFM alert $tag"; insight_id = $rfmInsight.id; metric = "rfm_persons:champions"; threshold = 0; enabled = $false })
    Check "RFM insight -> 201 with a segment metric" ($rfmAlert.Status -eq 201 -and $rfmAlert.Json.metric -eq "rfm_persons:champions")
    $rfmCheck = (S POST "/alerts/$($rfmAlert.Json.id)/check").Json
    Check "an RFM alert evaluates the segment customers -> $($rfmCheck.value)" ($rfmCheck.state -eq "ok" -and $rfmCheck.value -eq 0)
    Check "an RFM alert rejects a change condition -> 400" ((S POST "/alerts" (With @{ insight_id = $rfmInsight.id; metric = "rfm_persons:champions"; condition = "increase" })).Status -eq 400)
    Check "change condition with a non-positive percentage -> 400" ((S POST "/alerts" (With @{ condition = "increase"; threshold = 0 })).Status -eq 400)
    Check "unknown window -> 400" ((S POST "/alerts" (With @{ window = "month" })).Status -eq 400)
    Check "read API key cannot list alerts -> 403" ((K GET "/alerts").Status -eq 403)

    Write-Host "`n3) Firing, webhook and signature"
    $created = S POST "/alerts" $base
    $alert = $created.Json
    Check "create -> 201 with a secret shown to the manager" ($created.Status -eq 201 -and $alert.secret -like "whsec_*" -and $alert.state -eq "pending")
    $fired = WaitFor { (S GET "/alerts").Json.alerts | Where-Object { $_.id -eq $alert.id -and $_.state -eq "firing" } } 60
    Check "the background job evaluates the new alert: 3 > 2 -> firing" $fired
    $ok = WaitFor { @(Hooks).Count -ge 1 } 20
    $hook = @(Hooks)[0]
    $payload = $hook.body | ConvertFrom-Json
    Check "webhook received with state firing and value 3" ($ok -and $payload.state -eq "firing" -and $payload.value -eq 3 -and $payload.alert_id -eq $alert.id -and $payload.insight.name -eq $insight.name)
    Check "X-ReapDeep-Signature is the HMAC-SHA256 of the body with the alert secret" ($hook.signature -eq ("sha256=" + (Hmac $alert.secret $hook.body)))
    $check = (S POST "/alerts/$($alert.id)/check").Json
    Check "checking again while still firing sends nothing new" ($check.state -eq "firing" -and $null -eq $check.event -and @(Hooks).Count -eq 1)

    Write-Host "`n4) Resolving"
    $updated = S PUT "/alerts/$($alert.id)" @{ threshold = 10 }
    Check "raising the threshold keeps the state and schedules a check" ($updated.Status -eq 200 -and $updated.Json.state -eq "firing" -and $updated.Json.threshold -eq 10)
    $resolved = WaitFor { (S GET "/alerts").Json.alerts | Where-Object { $_.id -eq $alert.id -and $_.state -eq "ok" } } 60
    $ok = WaitFor { @(Hooks).Count -ge 2 } 20
    Check "3 is not above 10 -> ok, and a resolved webhook is sent" ($resolved -and $ok -and (@(Hooks)[1].body | ConvertFrom-Json).state -eq "resolved")
    $events = (S GET "/alerts/$($alert.id)/events").Json.events
    Check "history: resolved then fired, both delivered with HTTP 200 on the first attempt" (@($events).Count -eq 2 -and $events[0].kind -eq "resolved" -and $events[1].kind -eq "fired" -and $events[0].response_status -eq 200 -and $events[1].response_status -eq 200 -and $events[0].delivery_status -eq "delivered" -and $events[0].attempts -eq 1)

    Write-Host "`n4a) In-app notifications"
    $notes = (S GET "/notifications").Json
    $mine = @($notes.notifications | Where-Object { $_.title -like "*$($alert.name)*" })
    Check "firing and resolving left two notifications that link to the alerts tab" ($mine.Count -eq 2 -and $mine[0].kind -eq "alert_resolved" -and $mine[1].kind -eq "alert_fired" -and $mine[0].link -eq "#/alerts")
    Check "they start unread" ($notes.unread -ge 2 -and $mine[0].unread -eq $true)
    Check "marking them read clears the unread count" ((S POST "/notifications/read").Status -eq 204 -and (S GET "/notifications").Json.unread -eq 0)
    $prefs = @((S GET "/notifications/preferences").Json.preferences)
    Check "notification preferences list the five kinds" (@($prefs).Count -eq 5 -and @($prefs | Where-Object { $_.kind -eq "alert_fired" -and $_.enabled }).Count -eq 1)
    Check "muting a kind removes it from the list" ((S PUT "/notifications/preferences" @{ kind = "alert_fired"; enabled = $false }).Status -eq 204 -and @((S GET "/notifications").Json.notifications | Where-Object { $_.kind -eq "alert_fired" }).Count -eq 0)
    Check "unmuting a kind brings it back" ((S PUT "/notifications/preferences" @{ kind = "alert_fired"; enabled = $true }).Status -eq 204 -and @((S GET "/notifications").Json.notifications | Where-Object { $_.kind -eq "alert_fired" }).Count -ge 1)
    Check "a read key cannot read notification preferences -> 403" ((Send $plain GET "/notifications/preferences" $null @{ Authorization = "Bearer $readKey"; "X-Project-Id" = "1" }).Status -eq 403)
    Check "a read key cannot read notifications -> 403" ((Send $plain GET "/notifications" $null @{ Authorization = "Bearer $readKey"; "X-Project-Id" = "1" }).Status -eq 403)

    Write-Host "`n4b) Failed deliveries are retried"
    $flaky = (S POST "/alerts" (With @{ name = "Flaky $tag"; webhook_url = "http://host.docker.internal:$port/flaky"; enabled = $false })).Json
    $first = (S POST "/alerts/$($flaky.id)/check").Json.event
    Check "first attempt gets 503 -> pending with a next attempt time" ($first.kind -eq "fired" -and $first.delivery_status -eq "pending" -and $first.attempts -eq 1 -and $first.response_status -eq 503 -and $null -ne $first.next_attempt_at)
    $delivered = WaitFor { $e = @((S GET "/alerts/$($flaky.id)/events").Json.events)[0]; $e.delivery_status -eq "delivered" } 90
    $e = @((S GET "/alerts/$($flaky.id)/events").Json.events)[0]
    Check "the background job retries until the receiver accepts: delivered on attempt 3 -> $($e.delivery_status) / $($e.attempts)" ($delivered -and $e.attempts -eq 3 -and $e.response_status -eq 200 -and $null -eq $e.delivery_error -and $null -ne $e.delivered_at)
    $tries = @(Hooks "/flaky")
    Check "3 requests with the same delivery id, attempts 1-2-3 and the same signed body" ($tries.Count -eq 3 -and @($tries | Select-Object -ExpandProperty delivery -Unique).Count -eq 1 -and $tries[0].delivery -eq "$($first.id)" -and ($tries.attempt -join ",") -eq "1,2,3" -and @($tries | Select-Object -ExpandProperty body -Unique).Count -eq 1 -and $tries[2].signature -eq ("sha256=" + (Hmac $flaky.secret $tries[2].body)))
    $gone = (S POST "/alerts" (With @{ name = "Gone $tag"; webhook_url = "http://host.docker.internal:$port/gone"; enabled = $false })).Json
    $g = (S POST "/alerts/$($gone.id)/check").Json.event
    Start-Sleep 12
    Check "410 is not retried: failed after 1 attempt" ($g.delivery_status -eq "failed" -and $g.attempts -eq 1 -and @(Hooks "/gone").Count -eq 1 -and @((S GET "/alerts/$($gone.id)/events").Json.events)[0].attempts -eq 1)

    Write-Host "`n4d) Retrying a failed delivery by hand"
    $retry = S POST "/alerts/$($gone.id)/events/$($g.id)/retry"
    Check "retry of a failed delivery makes one more attempt -> still 410, failed, attempt 2" ($retry.Status -eq 200 -and $retry.Json.delivery_status -eq "failed" -and $retry.Json.attempts -eq 2 -and $retry.Json.response_status -eq 410 -and @(Hooks "/gone").Count -eq 2)
    $goneTries = @(Hooks "/gone")
    Check "the retry keeps the delivery id and body and sends attempt 2" ($goneTries[1].delivery -eq "$($g.id)" -and $goneTries[1].attempt -eq "2" -and $goneTries[1].body -eq $goneTries[0].body)
    $null = S PUT "/alerts/$($gone.id)" @{ webhook_url = "http://host.docker.internal:$port/fixed" }
    $fixed = S POST "/alerts/$($gone.id)/events/$($g.id)/retry"
    Check "after fixing the URL a retry delivers to the alert's current destination (attempt 3)" ($fixed.Status -eq 200 -and $fixed.Json.delivery_status -eq "delivered" -and $fixed.Json.attempts -eq 3 -and @(Hooks "/fixed").Count -eq 1 -and (Hooks "/fixed")[0].signature -eq ("sha256=" + (Hmac $gone.secret (Hooks "/fixed")[0].body)))
    Check "a delivered event cannot be retried -> 409" ((S POST "/alerts/$($gone.id)/events/$($g.id)/retry").Status -eq 409)
    Check "a pending or unknown event -> 409 / 404" ((S POST "/alerts/$($flaky.id)/events/$($first.id)/retry").Status -eq 409 -and (S POST "/alerts/$($gone.id)/events/999999999/retry").Status -eq 404)
    Check "a read API key cannot retry -> 403" ((K POST "/alerts/$($gone.id)/events/$($g.id)/retry").Status -eq 403)
    Check "the history shows the retried event once" (@((S GET "/alerts/$($gone.id)/events").Json.events).Count -eq 1)

    Write-Host "`n4e) Test notifications"
    $eventsBefore = @((S GET "/alerts/$($flaky.id)/events").Json.events).Count
    $t1 = S POST "/alerts/test" @{ name = "Draft $tag"; channel = "webhook"; webhook_url = "http://host.docker.internal:$port/testhook" }
    $th = @(Hooks "/testhook")
    $tBody = if ($th.Count) { $th[0].body | ConvertFrom-Json } else { $null }
    Check "test webhook for an unsaved alert is delivered with state test" ($t1.Status -eq 200 -and $t1.Json.delivered -eq $true -and $t1.Json.response_status -eq 200 -and $th.Count -eq 1 -and $tBody.state -eq "test" -and $tBody.alert_name -eq "Draft $tag" -and $th[0].delivery -eq "0")
    $t2 = S POST "/alerts/test" @{ alert_id = $flaky.id }
    $fh = @(Hooks "/flaky")
    Check "test for a saved alert uses its destination and signs with its secret" ($t2.Json.delivered -eq $true -and $fh.Count -eq 4 -and ($fh[3].body | ConvertFrom-Json).state -eq "test" -and $fh[3].signature -eq ("sha256=" + (Hmac $flaky.secret $fh[3].body)))
    Check "a test does not change the alert or its history" (@((S GET "/alerts/$($flaky.id)/events").Json.events).Count -eq $eventsBefore)
    $t3 = S POST "/alerts/test" @{ channel = "webhook"; webhook_url = "http://host.docker.internal:$port/gone" }
    Check "a failing test reports the receiver's answer -> HTTP 410" ($t3.Status -eq 200 -and $t3.Json.delivered -eq $false -and $t3.Json.response_status -eq 410 -and $t3.Json.error -eq "HTTP 410")
    Check "test destinations go through the URL and DNS checks -> 400" ((S POST "/alerts/test" @{ channel = "webhook"; webhook_url = "http://user:pw@example.com/x" }).Status -eq 400 -and (S POST "/alerts/test" @{ channel = "webhook"; webhook_url = "http://no-such-host-$tag.invalid/x" }).Status -eq 400)
    Check "unknown alert -> 404, read API key -> 403" ((S POST "/alerts/test" @{ alert_id = 999999999 }).Status -eq 404 -and (Send $plain POST "/alerts/test" '{"alert_id":1}' @{ Authorization = "Bearer $readKey" }).Status -eq 403)
    $t4 = S POST "/alerts/test" @{ name = "Mail test $tag"; channel = "email"; email_to = @("test-$tag@example.com") }
    $testMail = WaitFor { @((Invoke-RestMethod "http://127.0.0.1:8026/api/v1/messages?limit=50").messages | Where-Object { $_.Subject -eq "[ReapDeep] Test notification for Mail test $tag" }).Count -eq 1 } 30
    Check "test email arrives with a test subject" ($t4.Json.delivered -eq $true -and $testMail)
    foreach ($a in @($flaky, $gone)) { $null = S DELETE "/alerts/$($a.id)" }

    Write-Host "`n4c) Slack and email channels"
    $slack = (S POST "/alerts" (With @{ name = "Slack $tag"; channel = "slack"; webhook_url = "http://host.docker.internal:$port/slack"; enabled = $false })).Json
    $sEvent = (S POST "/alerts/$($slack.id)/check").Json.event
    $sHook = @(Hooks "/slack")
    $sBody = if ($sHook.Count) { $sHook[0].body | ConvertFrom-Json } else { $null }
    Check "slack: delivered as a text message naming the alert and the trend" ($sEvent.delivery_status -eq "delivered" -and $sHook.Count -eq 1 -and $sBody.text -like "*Slack $tag* is firing: 3 is above 2*" -and $sBody.text -match "Trend: Alert source $tag" -and @($sBody.PSObject.Properties).Count -eq 1)
    Check "slack: no signing secret is returned" ($null -eq $slack.secret -and $slack.channel -eq "slack")
    Check "email without recipients -> 400" ((S POST "/alerts" (With @{ name = "Mail bad $tag"; channel = "email"; webhook_url = $null; email_to = @() })).Status -eq 400)
    Check "invalid email address -> 400" ((S POST "/alerts" (With @{ name = "Mail bad $tag"; channel = "email"; email_to = @("not-an-address") })).Status -eq 400)
    $mailAlert = (S POST "/alerts" (With @{ name = "Mail $tag"; channel = "email"; webhook_url = $null; email_to = @("ops-$tag@example.com", "team-$tag@example.org"); enabled = $false })).Json
    $mEvent = (S POST "/alerts/$($mailAlert.id)/check").Json.event
    $mail = $null
    $gotMail = WaitFor {
        $list = (Invoke-RestMethod "http://127.0.0.1:8026/api/v1/messages?limit=50").messages
        $script:mail = @($list | Where-Object { $_.Subject -eq "[ReapDeep] Mail $tag is firing" })[0]
        $null -ne $script:mail
    } 30
    $to = @($mail.To | ForEach-Object { $_.Address } | Sort-Object) -join ","
    Check "email: delivered over SMTP to both recipients with the alert in the subject -> $to" ($mEvent.delivery_status -eq "delivered" -and $gotMail -and $to -eq "ops-$tag@example.com,team-$tag@example.org")
    $text = if ($mail) { (Invoke-RestMethod "http://127.0.0.1:8026/api/v1/message/$($mail.ID)").Text } else { "" }
    Check "email: plain text body with the value and the trend" ($text -match "3 is above 2" -and $text -match "Trend: Alert source $tag" -and $text -match "Value: 3")
    $switched = S PUT "/alerts/$($mailAlert.id)" @{ channel = "webhook"; webhook_url = $hookUrl }
    Check "switching an email alert to a webhook keeps it valid and clears the recipients" ($switched.Status -eq 200 -and $switched.Json.channel -eq "webhook" -and $null -eq $switched.Json.email_to)
    foreach ($a in @($slack, $mailAlert)) { $null = S DELETE "/alerts/$($a.id)" }

    Write-Host "`n5) Change against the previous window and formulas"
    $inc = (S POST "/alerts" (With @{ name = "Growth $tag"; condition = "increase"; threshold = 50; enabled = $false })).Json
    $r = (S POST "/alerts/$($inc.id)/check").Json
    Check "increase: 3 against 0 in the previous day -> firing (checked on demand while disabled)" ($r.state -eq "firing" -and $r.previous_value -eq 0 -and $r.event.kind -eq "fired")
    $per = (S POST "/alerts" (With @{ name = "Per user $tag"; insight_id = $sumInsight.id; condition = "below"; threshold = 25; enabled = $false })).Json
    $r = (S POST "/alerts/$($per.id)/check").Json
    Check "formula insight: sum / unique users = 60 / 3 = 20 < 25 -> firing -> $($r.value)" ($r.state -eq "firing" -and $r.value -eq 20)

    Write-Host "`n6) Root cause"
    $rcEvent = "rc_$tag"
    $rcNow = [DateTimeOffset]::UtcNow
    $rcBase = $rcNow.AddMinutes(-100).ToString("o")
    $rcCurrent = $rcNow.AddMinutes(-10).ToString("o")
    $rcRows = @(
        @{ event = $rcEvent; distinct_id = "rc-b1-$tag"; timestamp = $rcBase; properties = @{ '$device_type' = "mobile"; '$browser' = "Chrome"; '$os' = "Android"; plan = "pro" } },
        @{ event = $rcEvent; distinct_id = "rc-b2-$tag"; timestamp = $rcBase; properties = @{ '$device_type' = "desktop"; '$browser' = "Chrome"; '$os' = "Windows"; plan = "free" } },
        @{ event = $rcEvent; distinct_id = "rc-b3-$tag"; timestamp = $rcBase; properties = @{ '$device_type' = "desktop"; '$browser' = "Chrome"; '$os' = "Windows"; plan = "free" } },
        @{ event = $rcEvent; distinct_id = "rc-b4-$tag"; timestamp = $rcBase; properties = @{ '$device_type' = "desktop"; '$browser' = "Firefox"; '$os' = "macOS"; plan = "free" } },
        @{ event = $rcEvent; distinct_id = "rc-c1-$tag"; timestamp = $rcCurrent; properties = @{ '$device_type' = "mobile"; '$browser' = "Chrome"; '$os' = "Android"; plan = "pro" } },
        @{ event = $rcEvent; distinct_id = "rc-c2-$tag"; timestamp = $rcCurrent; properties = @{ '$device_type' = "mobile"; '$browser' = "Chrome"; '$os' = "Android"; plan = "pro" } },
        @{ event = $rcEvent; distinct_id = "rc-c3-$tag"; timestamp = $rcCurrent; properties = @{ '$device_type' = "mobile"; '$browser' = "Chrome"; '$os' = "Android"; plan = "free" } },
        @{ event = $rcEvent; distinct_id = "rc-c4-$tag"; timestamp = $rcCurrent; properties = @{ '$device_type' = "mobile"; '$browser' = "Safari"; '$os' = "iOS"; plan = "free" } },
        @{ event = $rcEvent; distinct_id = "rc-c5-$tag"; timestamp = $rcCurrent; properties = @{ '$device_type' = "mobile"; '$browser' = "Safari"; '$os' = "iOS"; plan = "free" } },
        @{ event = $rcEvent; distinct_id = "rc-c6-$tag"; timestamp = $rcCurrent; properties = @{ '$device_type' = "desktop"; '$browser' = "Chrome"; '$os' = "Windows"; plan = "free" } }
    )
    $rcBody = @{ api_key = "pk_dev_local"; batch = $rcRows } | ConvertTo-Json -Depth 6 -Compress
    $rcResponse = $plain.PostAsync("http://localhost:8000/capture", (New-Object System.Net.Http.StringContent($rcBody, [Text.Encoding]::UTF8, "text/plain"))).Result
    Check "root cause events accepted" ([int]$rcResponse.StatusCode -eq 202)
    $rcIngested = WaitFor { (S POST "/query/trends" @{ series = @(@{ event = $rcEvent }) }).Json.results[0].total -eq 10 } 60
    Check "10 root cause events are queryable" $rcIngested
    $rcInsight = (S POST "/insights" @{ name = "Root cause $tag"; kind = "trends"; query = @{ series = @(@{ event = $rcEvent; metric = "total" }); filters = @(); deduplicate = $false; chart = "line" } }).Json
    $rcAlert = (S POST "/alerts" @{ name = "Root cause alert $tag"; insight_id = $rcInsight.id; condition = "increase"; threshold = 40; window = "hour";
        webhook_url = $hookUrl; enabled = $false; root_cause_dimensions = @(@{ scope = "event"; property = "plan" }) }).Json
    Check "an alert keeps its extra root cause dimension" (@($rcAlert.root_cause_dimensions).Count -eq 1 -and $rcAlert.root_cause_dimensions[0].property -eq "plan")
    $rcCheck = (S POST "/alerts/$($rcAlert.id)/check").Json
    Check "the root cause alert fires" ($rcCheck.state -eq "firing" -and $null -ne $rcCheck.event)
    $rcEventId = $rcCheck.event.id
    $rcReady = WaitFor {
        $event = @((S GET "/alerts/$($rcAlert.id)/events").Json.events) | Where-Object { $_.id -eq $rcEventId } | Select-Object -First 1
        $event.root_cause_status -eq "ready"
    } 60
    Check "the fired event stores a ready root cause" $rcReady
    $rootCause = (S GET "/alerts/$($rcAlert.id)/events/$rcEventId/root-cause").Json
    Check "root cause totals are 6 current against 4 baseline" ($rootCause.status -eq "ready" -and $rootCause.result.current_total -eq 6 -and $rootCause.result.baseline_total -eq 4 -and $rootCause.result.delta -eq 2)
    $top = @($rootCause.result.top_segments)[0]
    Check "mobile explains the jump" ($top.scope -eq "event" -and $top.property -eq '$device_type' -and $top.value -eq "mobile" -and $top.current -eq 5 -and $top.baseline -eq 1 -and $top.delta -eq 4)
    $rcDimensions = @($rootCause.result.dimensions | ForEach-Object { $_.property })
    Check "the extra plan dimension was scanned" ($rcDimensions -contains "plan" -and $rcDimensions -contains '$device_type')
    $project = (S GET "/project").Json
    $orgAi = (S GET "/organization/ai").Json
    $fakeProvider = @($orgAi.providers | Where-Object { $_.name -eq "fake" })
    if ($fakeProvider.Count -gt 0 -and @($project.ai_features) -contains "insight_explain") {
        $beforeAlertProviderChoice = $orgAi.provider_choice
        $alertProviderChanged = $true
        $null = S PUT "/organization/ai" @{ provider = "fake" }
        $rcExplain = S POST "/alerts/$($rcAlert.id)/events/$rcEventId/root-cause/explain"
        Check "the fake model narrates the stored root cause" ($rcExplain.Status -eq 200 -and -not [string]::IsNullOrWhiteSpace($rcExplain.Json.summary))
    }
    else {
        Write-Host "  SKIP root cause explanation (fake model with insight_explain is required)"
    }
    $null = S PUT "/alerts/$($funnelAlert.Json.id)" @{ condition = "below"; threshold = 100 }
    $funnelCheck = (S POST "/alerts/$($funnelAlert.Json.id)/check").Json
    $funnelRoot = (S GET "/alerts/$($funnelAlert.Json.id)/events/$($funnelCheck.event.id)/root-cause").Json
    Check "a funnel alert stores an unsupported root cause reason" ($funnelCheck.state -eq "firing" -and $funnelRoot.status -eq "unsupported" -and $funnelRoot.error -eq "insight_kind")
    $null = S DELETE "/insights/$($rcInsight.id)"

    Write-Host "`n6b) Web analytics alerts"
    $webNow = [DateTimeOffset]::UtcNow
    $webPath = "/web-alert-$tag"
    $webRows = @()
    foreach ($k in 1..3) {
        $webRows += @{ event = '$pageview'; distinct_id = "web$k-$tag"; timestamp = $webNow.AddMinutes(-5).ToString("o");
            properties = @{ '$pathname' = $webPath; '$session_id' = "webs-$k-$tag"; '$device_type' = "Desktop"; '$browser' = "Chrome"; '$os' = "Windows" } }
    }
    $webBody = @{ api_key = "pk_dev_local"; batch = $webRows } | ConvertTo-Json -Depth 6 -Compress
    $webResponse = $plain.PostAsync("http://localhost:8000/capture", (New-Object System.Net.Http.StringContent($webBody, [Text.Encoding]::UTF8, "text/plain"))).Result
    Check "web alert events accepted" ([int]$webResponse.StatusCode -eq 202)
    $webFilter = @(@{ scope = "event"; property = "pathname"; op = "eq"; value = $webPath })
    $webRange = @{ date_from = $webNow.AddHours(-1).ToString("o"); date_to = $webNow.AddMinutes(1).ToString("o"); interval = "hour"; filters = $webFilter }
    $webReady = WaitFor { (S POST "/query/web" $webRange).Json.current.pageviews -eq 3 } 120
    Check "3 web pageviews are queryable" $webReady
    $webInsight = (S POST "/insights" @{ name = "Web alert $tag"; kind = "web"; query = @{ filters = $webFilter; interval = "hour" } }).Json
    $webAlert = S POST "/alerts" @{ name = "Web alerts $tag"; insight_id = $webInsight.id; metric = "web:pageviews"; condition = "above"; threshold = 2; window = "hour"; webhook_url = $hookUrl; enabled = $false }
    Check "web insight -> 201 with web:pageviews" ($webAlert.Status -eq 201 -and $webAlert.Json.metric -eq "web:pageviews")
    $webCheck = S POST "/alerts/$($webAlert.Json.id)/check"
    Check "web alert check uses the exact pageviews -> $($webCheck.Json.value)" ($webCheck.Json.state -eq "firing" -and $webCheck.Json.value -eq 3)
    $badWeb = S POST "/alerts" @{ name = "Bad web $tag"; insight_id = $webInsight.id; metric = "web:nope"; condition = "above"; threshold = 1; window = "hour"; webhook_url = $hookUrl; enabled = $false }
    Check "unknown web metric -> 400 alert.unknown_web_metric" ($badWeb.Status -eq 400 -and $badWeb.Json.code -eq "alert.unknown_web_metric")
    $null = S DELETE "/alerts/$($webAlert.Json.id)"
    $null = S DELETE "/insights/$($webInsight.id)"

    Write-Host "`n7) Errors and cleanup"
    $bad = (S POST "/alerts" (With @{ name = "Broken $tag"; insight_id = $broken.id; enabled = $false })).Json
    $r = (S POST "/alerts/$($bad.id)/check").Json
    Check "an insight that cannot run puts the alert in error with a message" ($r.state -eq "error" -and $r.message -match "property" -and $r.event.kind -eq "error")
    $r2 = (S POST "/alerts/$($bad.id)/check").Json
    Check "a repeated error is not logged twice" ($r2.state -eq "error" -and $null -eq $r2.event)
    $null = S DELETE "/insights/$($insight.id)"
    Check "deleting the insight deletes its alerts" (-not ((S GET "/alerts").Json.alerts | Where-Object { $_.id -in @($alert.id, $inc.id) }))
    foreach ($a in @($per, $bad)) { $null = S DELETE "/alerts/$($a.id)" }
    foreach ($i in @($sumInsight, $broken, $funnel, $rfmInsight)) { $null = S DELETE "/insights/$($i.id)" }
    Check "alerts of this run removed" (-not ((S GET "/alerts").Json.alerts | Where-Object { $_.name -like "*$tag" }))
}
finally {
    if ($alertProviderChanged) {
        $providerJson = if ($null -eq $beforeAlertProviderChoice) { "null" } else { ConvertTo-Json -InputObject $beforeAlertProviderChoice -Compress }
        try { $null = S PUT "/organization/ai" ('{"provider":' + $providerJson + '}') }
        catch { Write-Host "Could not restore the organization provider: $($_.Exception.Message)" }
    }
    Stop-Job $receiver -ErrorAction SilentlyContinue
    Remove-Job $receiver -Force -ErrorAction SilentlyContinue
    Remove-Item $hookLog -ErrorAction SilentlyContinue
}

if ($script:failed -eq 0) { Write-Host "`nPASSED: all alert checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
