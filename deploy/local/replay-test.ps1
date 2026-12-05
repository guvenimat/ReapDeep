$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.IO.Compression

$envValues = Initialize-LocalEnv
$readKey = $envValues.READ_API_KEY
$api = "http://localhost:8001/api/v1"
$capture = "http://localhost:8000/capture"
$replayUrl = "http://localhost:8000/replay"
$tag = "replay" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$script:failed = 0
$script:checks = 0

function Check($desc, $cond) {
    $script:checks++
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}
function New-Client {
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.CookieContainer = New-Object System.Net.CookieContainer
    New-Object System.Net.Http.HttpClient($handler)
}
$owner = New-Client
$plain = New-Object System.Net.Http.HttpClient
function Send($client, [string]$method, [string]$url, $body = $null, [hashtable]$headers = @{}) {
    for ($attempt = 0; $attempt -lt 3; $attempt++) {
        $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), $url)
        foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
        if ($null -ne $body) {
            $text = if ($body -is [string]) { $body } else { ConvertTo-Json $body -Depth 8 -Compress }
            $req.Content = New-Object System.Net.Http.StringContent($text, [Text.Encoding]::UTF8, "application/json")
        }
        $r = $client.SendAsync($req).Result
        if ([int]$r.StatusCode -ne 429) { break }
        $wait = if ($r.Headers.RetryAfter -and $r.Headers.RetryAfter.Delta) { [int]$r.Headers.RetryAfter.Delta.Value.TotalSeconds + 1 } else { 20 }
        Start-Sleep $wait
    }
    $t = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $t; Json = $(if ($t) { try { $t | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function Project([string]$method, [string]$path, $body = $null) {
    Send $owner $method "$api$path" $body @{ "X-Project-Id" = "$projectId" }
}
function Recordings {
    $r = Project GET "/recordings"
    if ($r.Status -ne 200) { return @() }
    return @($r.Json.recordings)
}
function Replay($body) { Send $plain POST $replayUrl $body }
function Expand-Gzip([byte[]]$bytes) {
    $input = New-Object IO.MemoryStream(, $bytes)
    $gzip = New-Object IO.Compression.GZipStream($input, [IO.Compression.CompressionMode]::Decompress)
    $output = New-Object IO.MemoryStream
    $gzip.CopyTo($output)
    $gzip.Dispose()
    return [Text.Encoding]::UTF8.GetString($output.ToArray())
}

if ((Send $owner POST "$api/auth/login" @{ email = $envValues.ADMIN_EMAIL; password = $envValues.ADMIN_PASSWORD }).Status -ne 200) { throw "login failed (rate limited? wait a minute)" }
$project = (Send $owner POST "$api/projects" @{ name = "Replay $tag"; timezone = "Europe/Istanbul" } @{ "X-Project-Id" = "1" }).Json
if (-not $project.id) { throw "could not create the test project" }
$projectId = $project.id
$publicKey = $project.public_key
$projectName = $project.name
$user = "replay-user-$tag"
$window = "w-$tag"
$session = "s-$tag"
$now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$small = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"type":2,"timestamp":' + $now + '}'))
function Body([string]$sid, [string]$wid, [string]$distinct, [int]$seq, [string]$data, [string]$encoding = "none") {
    @{ api_key = $publicKey; session_id = $sid; window_id = $wid; distinct_id = $distinct; seq = $seq; first_timestamp = $now; last_timestamp = $now; encoding = $encoding; data = $data }
}

Write-Host "`n1) Disabled replay stores nothing"
$deadline = (Get-Date).AddSeconds(50)
do {
    Start-Sleep 3
    $disabled = Replay (Body $session $window $user 0 $small)
} until ($disabled.Status -eq 204 -or (Get-Date) -gt $deadline)
Check "disabled replay returns 204" ($disabled.Status -eq 204)
Check "no recording is listed" (@(Recordings).Count -eq 0)

Write-Host "`n2) Enable replay and wait for the project cache"
Check "a manager enables replay" ((Project PUT "/project/replay" @{ enabled = $true; sample_rate = 100 }).Status -eq 200)
$probe = "probe-$tag"
$deadline = (Get-Date).AddSeconds(50)
do {
    Start-Sleep 3
    $null = Replay (Body $probe $window "probe-$tag" 0 $small)
    $probeRow = @(Recordings | Where-Object { $_.session_id -eq $probe })
} until ($probeRow.Count -eq 1 -or (Get-Date) -gt $deadline)
Check "ingestion picks up replay within 50 s" ($probeRow.Count -eq 1)
$null = Project DELETE "/recordings/$probe"

Write-Host "`n3) Real browser recording"
$sdk = (Resolve-Path (Join-Path (Join-Path $PSScriptRoot "..") "..\sdk\js")).Path
if (-not (Test-Path (Join-Path $sdk "dist\reapdeep-replay.min.js"))) { & npm run build }
$server = Start-Process node -ArgumentList "demo/serve.mjs" -WorkingDirectory $sdk -PassThru -WindowStyle Hidden
$chrome = if ($env:OS -eq 'Windows_NT') { "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" } else { "/usr/bin/google-chrome" }
$temp = if ($env:TEMP) { $env:TEMP } else { [IO.Path]::GetTempPath() }
$cdpPort = 9444
$profile = Join-Path $temp "rd-replay-$tag"
$ingest = $capture.Replace('/capture', '')
$pageUrl = "http://localhost:5500/replay.html?key=$publicKey&api=$ingest&project=$projectId&user=$user"
try {
    Start-Sleep 1
    Start-Process $chrome -ArgumentList @("--headless=new", "--disable-gpu", "--no-first-run", "--remote-debugging-port=$cdpPort",
        "--user-data-dir=$profile", "--window-size=1200,900", "about:blank")
    $deadline = (Get-Date).AddSeconds(20)
    do { Start-Sleep -Milliseconds 300; try { $browserWs = (Invoke-RestMethod "http://127.0.0.1:$cdpPort/json/version").webSocketDebuggerUrl } catch {} } until ($browserWs -or (Get-Date) -gt $deadline)
    if (-not $browserWs) { throw "Chrome DevTools did not start" }
    $script:cdpId = 0
    function CdpCall($ws, [string]$method, $params) {
        $id = ++$script:cdpId
        $msg = @{ id = $id; method = $method; params = $params } | ConvertTo-Json -Depth 6 -Compress
        $bytes = [Text.Encoding]::UTF8.GetBytes($msg)
        $ws.SendAsync((New-Object 'ArraySegment[byte]' -ArgumentList @(, $bytes)), 'Text', $true, [Threading.CancellationToken]::None).Wait()
        $buf = New-Object byte[] 1048576
        while ($true) {
            $ms = New-Object IO.MemoryStream
            do {
                $r = $ws.ReceiveAsync((New-Object 'ArraySegment[byte]' -ArgumentList @(, $buf)), [Threading.CancellationToken]::None).Result
                $ms.Write($buf, 0, $r.Count)
            } until ($r.EndOfMessage)
            $resp = [Text.Encoding]::UTF8.GetString($ms.ToArray()) | ConvertFrom-Json
            if ($resp.id -eq $id) { return $resp }
        }
    }
    function Page([string]$url, [string]$ready, [string]$action = "") {
        $target = Invoke-RestMethod -Method Put "http://127.0.0.1:$cdpPort/json/new?$([uri]::EscapeDataString($url))"
        $ws = New-Object System.Net.WebSockets.ClientWebSocket
        $ws.ConnectAsync([uri]$target.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()
        try {
            $deadline = (Get-Date).AddSeconds(20)
            do {
                Start-Sleep -Milliseconds 250
                $ok = (CdpCall $ws "Runtime.evaluate" @{ expression = "Boolean($ready)"; returnByValue = $true }).result.result.value
            } until ($ok -or (Get-Date) -gt $deadline)
            if ($action) { $null = CdpCall $ws "Runtime.evaluate" @{ expression = $action; returnByValue = $true } }
            return (CdpCall $ws "Runtime.evaluate" @{ expression = "document.documentElement.outerHTML"; returnByValue = $true }).result.result.value
        }
        finally {
            $ws.Dispose()
        }
    }
    $html = Page $pageUrl "window.__replayReady" "(function(){const i=document.querySelector('#secret-input');const set=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set;set.call(i,'secret-typed-value');i.dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#buy').click();return true})()"
    Check "the replay test page loads and accepts input" ($html -match 'secret-input')
    Start-Sleep 12
    $deadline = (Get-Date).AddSeconds(45)
    do {
        Start-Sleep 2
        $recording = @(Recordings | Where-Object { $_.distinct_id -eq $user })[0]
    } until ($recording -or (Get-Date) -gt $deadline)
    Check "the browser recording appears in the list" ($null -ne $recording)
    if ($recording) {
        $sid = $recording.session_id
        $detail = Project GET "/recordings/$sid"
        $firstWindow = @($detail.Json.chunks)[0].window_id
        $encoded = ""
        $from = 0
        do {
            $batch = Project GET "/recordings/$sid/chunks?window_id=$firstWindow&from_seq=$from"
            foreach ($chunk in @($batch.Json.chunks)) {
                $bytes = [Convert]::FromBase64String($chunk.data)
                $text = if ($chunk.encoding -eq 'gzip') { Expand-Gzip $bytes } else { [Text.Encoding]::UTF8.GetString($bytes) }
                $encoded += $text
            }
            $from = $batch.Json.next_seq
        } until ($null -eq $from)
        Check "a full snapshot is present" ($encoded -match '"type":2')
        Check "the typed secret is not in the recording" (-not ($encoded -match 'secret-typed-value'))
        Check "the batch endpoint returns chunk data" ($encoded.Length -gt 0)
        $deadline = (Get-Date).AddSeconds(120)
        do {
            Start-Sleep 3
            $events = Project GET "/recordings/$sid/events"
            $pageview = @($events.Json.events | Where-Object { $_.event -eq '$pageview' })
        } until ($pageview.Count -gt 0 -or (Get-Date) -gt $deadline)
        Check "the session timeline returns the pageview" ($pageview.Count -gt 0)
        Check "an invalid session id is a 400" ((Replay (Body 'bad!' $window $user 1 $small)).Status -eq 400)
        $large = [Convert]::ToBase64String((New-Object byte[] 1500001))
        Check "1,500,001 decoded bytes is a catalog 413" ((Replay (Body $session $window $user 2 $large)).Status -eq 413)
        Check "a read key can list recordings" ((Send $plain GET "$api/recordings" $null @{ Authorization = "Bearer $readKey"; "X-Project-Id" = "1" }).Status -eq 200)
        Check "a read key cannot delete a recording" ((Send $plain DELETE "$api/recordings/$sid" $null @{ Authorization = "Bearer $readKey"; "X-Project-Id" = "1" }).Status -eq 403)
        Check "the owner deletes the recording" ((Project DELETE "/recordings/$sid").Status -eq 204)
        $deadline = (Get-Date).AddSeconds(40)
        do {
            Start-Sleep 2
            $chunkStatus = (Project GET "/recordings/$sid/chunks?window_id=$firstWindow&from_seq=0").Status
        } until ($chunkStatus -eq 404 -or (Get-Date) -gt $deadline)
        Check "the deleted recording's chunk is gone" ($chunkStatus -eq 404)

        Start-Sleep 3
        $person = @((Project GET "/persons?search=$user&identified=true").Json.persons)[0]
        Check "the browser session created a person" ($null -ne $person)
        if ($person) {
            $second = "s2-$tag"
            $null = Replay (Body $second $window $user 0 $small)
            Check "a replay is linked to the person" (@(Recordings | Where-Object { $_.session_id -eq $second }).Count -eq 1)
            Check "person deletion is accepted" ((Project POST "/deletion-requests" @{ target_type = "person"; target_id = $person.id }).Status -eq 202)
            $deadline = (Get-Date).AddSeconds(90)
            do {
                Start-Sleep 3
                $remaining = @(Recordings | Where-Object { $_.session_id -eq $second })
                $chunk = (Project GET "/recordings/$second/chunks?window_id=$window&from_seq=0").Status
            } until (($remaining.Count -eq 0 -and $chunk -eq 404) -or (Get-Date) -gt $deadline)
            Check "person deletion hides and removes the replay" ($remaining.Count -eq 0 -and $chunk -eq 404)
        }
    }
}
finally {
    if ($browserWs) {
        try {
            $bws = New-Object System.Net.WebSockets.ClientWebSocket
            $bws.ConnectAsync([uri]$browserWs, [Threading.CancellationToken]::None).Wait()
            $null = CdpCall $bws "Browser.close" @{}
        } catch {}
    }
    if ($server) { Stop-Process -Id $server.Id -ErrorAction SilentlyContinue }
    Start-Sleep 1
    Remove-Item $profile -Recurse -Force -ErrorAction SilentlyContinue
}
Check "the test project is deleted" ((Project DELETE "/project" @{ confirm = $projectName }).Status -eq 202)

if ($script:failed -eq 0) { Write-Host "`nPASSED: replay ingestion, privacy, retention and deletion ($script:checks checks)" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed of $script:checks checks failed" -ForegroundColor Red; exit 1 }
