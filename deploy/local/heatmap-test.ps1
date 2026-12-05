$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$readKey = $envValues.READ_API_KEY
$api = "http://localhost:8001/api/v1"
$capture = "http://localhost:8000/capture"
$tag = "hm" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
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
function Send($client, [string]$method, [string]$url, $body = $null, [hashtable]$headers = @{}) {
    for ($attempt = 0; $attempt -lt 3; $attempt++) {
        $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), $url)
        foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
        if ($null -ne $body) {
            $text = if ($body -is [string]) { $body } else { ConvertTo-Json $body -Depth 10 -Compress }
            $req.Content = New-Object System.Net.Http.StringContent($text, [Text.Encoding]::UTF8, "application/json")
        }
        $r = $client.SendAsync($req).Result
        if ([int]$r.StatusCode -ne 429) { break }
        $wait = if ($r.Headers.RetryAfter -and $r.Headers.RetryAfter.Delta) { [int]$r.Headers.RetryAfter.Delta.Value.TotalSeconds + 1 } else { 20 }
        Write-Host "  (429, waiting $wait s)" -ForegroundColor Yellow
        Start-Sleep $wait
    }
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $text; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function WaitFor([scriptblock]$probe, [int]$seconds = 90) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        $value = & $probe
        if ($value) { return $true }
        Start-Sleep 3
    } until ((Get-Date) -gt $deadline)
    return $false
}
function Events([string]$event, [string]$distinct) {
    $query = "?event=$([uri]::EscapeDataString($event))&distinct_id=$([uri]::EscapeDataString($distinct))&limit=10"
    Send $owner GET "$api/events$query" $null @{ "X-Project-Id" = "$($project.id)" }
}
function Heatmap($body, [switch]$Fresh) {
    $headers = @{ "X-Project-Id" = "$($project.id)" }
    if ($Fresh) { $headers["Cache-Control"] = "no-cache" }
    Send $owner POST "$api/query/heatmap" $body $headers
}

$owner = New-Client
$plain = New-Object System.Net.Http.HttpClient

if ((Send $owner POST "$api/auth/login" @{ email = $envValues.ADMIN_EMAIL; password = $envValues.ADMIN_PASSWORD }).Status -ne 200) { throw "login failed (rate limited? wait a minute)" }
$project = (Send $owner POST "$api/projects" @{ name = "Heatmap $tag"; timezone = "Europe/Istanbul" } @{ "X-Project-Id" = "1" }).Json
if (-not $project.id) { throw "could not create the test project" }
$np = @{ "X-Project-Id" = "$($project.id)" }
$projectReadKey = (Send $owner POST "$api/api-keys" @{ name = "heatmap read $tag"; scope = 'read' } $np).Json.key
if (-not $projectReadKey) { throw "could not create the test read key" }
$now = [DateTime]::UtcNow
$ts = $now.AddMinutes(-5).ToString("o")
$from = $now.AddHours(-2).ToString("o")
$to = $now.AddHours(1).ToString("o")

function Hit([string]$event, [string]$id, [string]$selector, [string]$tagName, [string]$text, [double]$x, [int]$y, [int]$width, [string]$path, [string]$type = "") {
    $props = @{
        '$pathname' = $path
        '$current_url' = "https://shop.example$path"
        '$host' = "shop.example"
        '$el_tag' = $tagName
        '$el_text' = $text
        '$el_selector' = $selector
        '$el_chain' = "$tagName < main"
        '$click_x_ratio' = $x
        '$click_y' = $y
        '$viewport_width' = $width
        '$viewport_height' = 900
        '$page_height' = 3200
    }
    if ($type) { $props['$event_type'] = $type }
    @{ event = $event; distinct_id = $id; timestamp = $ts; properties = $props }
}
function Batch($events) {
    $response = $null
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $response = Send $plain POST $capture @{ api_key = $project.public_key; batch = @($events) }
        if ($response.Status -ne 401) { return $response }
        Start-Sleep 2
    }
    return $response
}

Write-Host "`n1) Disabled switch drops autocapture"
Check "autocapture starts disabled" ((Send $owner GET "$api/project/autocapture" $null $np).Json.enabled -eq $false)
Check "autocapture can be written by a manager" ((Send $owner PUT "$api/project/autocapture" @{ enabled = $false } $np).Status -eq 200)
$drop = "drop-$tag"
$normal = "normal-$tag"
$r = Batch @(
    (Hit '$autocapture' $drop '[data-rd-name="cta"]' 'button' 'Buy' 0.1 25 1440 '/pricing' 'click'),
    (Hit '$rageclick' $drop '[data-rd-name="cta"]' 'button' 'Buy' 0.1 25 1440 '/pricing'),
    @{ event = $normal; distinct_id = "normal-$tag"; timestamp = $ts; properties = @{ '$pathname' = '/pricing' } }
)
Check "the batch is accepted while autocapture is off ($($r.Status))" ($r.Status -eq 202 -and $r.Json.accepted -eq 1 -and $r.Json.rejected -eq 0)
Check "the normal event arrives" (WaitFor { @((Events $normal "normal-$tag").Json.events).Count -eq 1 })
Check "the autocapture event is absent" (@((Events '$autocapture' $drop).Json.events).Count -eq 0)
Check "the rageclick event is absent" (@((Events '$rageclick' $drop).Json.events).Count -eq 0)

Write-Host "`n2) Enabled switch accepts autocapture after the project refresh"
Check "a manager turns autocapture on" ((Send $owner PUT "$api/project/autocapture" @{ enabled = $true } $np).Status -eq 200)
$probe = "probe-$tag"
Check "ingestion picks up the switch" (WaitFor {
    $null = Batch @((Hit '$autocapture' $probe '[data-rd-name="probe"]' 'button' 'Probe' 0.2 30 1440 '/probe' 'change'))
    @((Events '$autocapture' $probe).Json.events).Count -eq 1
} 75)

$events = @(
    (Hit '$autocapture' "a1-$tag" '[data-rd-name="cta"]' 'button' 'Buy' 0.1 25 1440 '/pricing' 'click'),
    (Hit '$autocapture' "a2-$tag" '[data-rd-name="cta"]' 'button' 'Buy' 0.1 25 1440 '/pricing' 'click'),
    (Hit '$autocapture' "a1-$tag" '[data-rd-name="cta"]' 'button' 'Buy' 0.1 25 1440 '/pricing' 'click'),
    (Hit '$autocapture' "b1-$tag" '[data-rd-name="buy"]' 'button' 'Buy now' 0.3 45 1440 '/pricing' 'click'),
    (Hit '$autocapture' "b1-$tag" '[data-rd-name="buy"]' 'button' 'Buy now' 0.3 45 1440 '/pricing' 'click'),
    (Hit '$autocapture' "b1-$tag" '[data-rd-name="cta"]' 'button' 'Buy' 0.5 65 1440 '/pricing' 'click'),
    (Hit '$autocapture' "m1-$tag" '[data-rd-name="mobile"]' 'button' 'Mobile buy' 0.2 35 390 '/pricing' 'click'),
    (Hit '$autocapture' "about-$tag" '[data-rd-name="about"]' 'a' 'About' 0.4 100 1440 '/about' 'click'),
    (Hit '$rageclick' "r1-$tag" '[data-rd-name="cta"]' 'button' 'Buy' 0.1 25 1440 '/pricing'),
    (Hit '$autocapture' "change-$tag" '[data-rd-name="cta"]' 'button' 'Buy' 0.1 25 1440 '/pricing' 'change')
)
Check "known clicks are accepted" ((Batch $events).Status -eq 202)
Check "known clicks reach the heatmap" (WaitFor { (Heatmap @{ date_from = $from; date_to = $to; pathname = '/pricing'; event = '$autocapture'; viewport = 'desktop'; filters = @() } -Fresh).Json.total_clicks -eq 6 } 120)

Write-Host "`n3) Known heatmap answers"
$r = (Heatmap @{ date_from = $from; date_to = $to; pathname = '/pricing'; event = '$autocapture'; viewport = 'desktop'; filters = @() } -Fresh).Json
$points = @($r.points)
$p1 = @($points | Where-Object { $_.x -eq 5 -and $_.y -eq 1 })[0]
$p2 = @($points | Where-Object { $_.x -eq 15 -and $_.y -eq 2 })[0]
$p3 = @($points | Where-Object { $_.x -eq 25 -and $_.y -eq 3 })[0]
Check "desktop bins are 3/2/1 at x 5/15/25 -> $($p1.count)/$($p2.count)/$($p3.count)" ($p1.count -eq 3 -and $p2.count -eq 2 -and $p3.count -eq 1)
Check "max_y is the highest click -> $($r.max_y)" ($r.max_y -eq 65)
Check "total desktop clicks are 6" ($r.total_clicks -eq 6)
$cta = @($r.elements | Where-Object { $_.selector -eq '[data-rd-name="cta"]' })[0]
$buy = @($r.elements | Where-Object { $_.selector -eq '[data-rd-name="buy"]' })[0]
Check "element ranking: cta 4/3, buy 2/1 -> $($cta.clicks)/$($cta.visitors) $($buy.clicks)/$($buy.visitors)" ($cta.clicks -eq 4 -and $cta.visitors -eq 3 -and $buy.clicks -eq 2 -and $buy.visitors -eq 1)
$pages = @($r.pages)
Check "pages include /pricing and /about -> $($pages.pathname -join ',')" ($pages.pathname -contains '/pricing' -and $pages.pathname -contains '/about')
Check "pages carry the host" ((@($pages | Where-Object { $_.pathname -eq '/pricing' })[0]).host -eq 'shop.example')

$mobile = (Heatmap @{ date_from = $from; date_to = $to; pathname = '/pricing'; event = '$autocapture'; viewport = 'mobile'; filters = @() } -Fresh).Json
Check "the mobile viewport has one click" ($mobile.total_clicks -eq 1 -and @($mobile.points)[0].x -eq 10 -and @($mobile.points)[0].y -eq 1)
$rage = (Heatmap @{ date_from = $from; date_to = $to; pathname = '/pricing'; event = '$rageclick'; viewport = 'all'; filters = @() } -Fresh).Json
Check "rageclick mode returns one point" ($rage.total_clicks -eq 1 -and @($rage.points).Count -eq 1)
$filtered = (Heatmap @{ date_from = $from; date_to = $to; pathname = '/pricing'; event = '$autocapture'; viewport = 'all'; filters = @(@{ scope = 'event'; property = '$el_selector'; op = 'eq'; value = '[data-rd-name="buy"]' }) } -Fresh).Json
Check "event filters narrow the points to 2 clicks" ($filtered.total_clicks -eq 2 -and @($filtered.points).Count -eq 1)
$pagesOnly = Heatmap @{ date_from = $from; date_to = $to; event = '$autocapture'; viewport = 'all'; filters = @() } -Fresh
Check "a missing pathname returns pages only" ($pagesOnly.Status -eq 200 -and @($pagesOnly.Json.points).Count -eq 0 -and @($pagesOnly.Json.elements).Count -eq 0 -and @($pagesOnly.Json.pages).Count -ge 2)
$emptyPage = (Heatmap @{ date_from = $from; date_to = $to; pathname = '/no-clicks'; event = '$autocapture'; viewport = 'all'; filters = @() } -Fresh).Json
Check "a page without clicks returns empty points and max_y 0" ($emptyPage.total_clicks -eq 0 -and @($emptyPage.points).Count -eq 0 -and $emptyPage.max_y -eq 0)

Write-Host "`n4) Validation and access"
Check "an invalid pathname -> 400 analysis.heatmap_invalid_pathname" ((Heatmap @{ date_from = $from; date_to = $to; pathname = 'pricing'; filters = @() } -Fresh).Status -eq 400 -and (Heatmap @{ date_from = $from; date_to = $to; pathname = 'pricing'; filters = @() } -Fresh).Json.code -eq 'analysis.heatmap_invalid_pathname')
Check "an invalid event -> 400" ((Heatmap @{ date_from = $from; date_to = $to; pathname = '/pricing'; event = 'click'; filters = @() } -Fresh).Status -eq 400)
Check "an invalid viewport -> 400" ((Heatmap @{ date_from = $from; date_to = $to; pathname = '/pricing'; viewport = 'wide'; filters = @() } -Fresh).Status -eq 400)
Check "a person filter -> 400 analysis.heatmap_event_filters_only" ((Heatmap @{ date_from = $from; date_to = $to; pathname = '/pricing'; filters = @(@{ scope = 'person'; property = 'plan'; op = 'eq'; value = 'pro' }) } -Fresh).Status -eq 400)
$readBody = @{ date_from = $from; date_to = $to; pathname = '/pricing'; event = '$autocapture'; viewport = 'all'; filters = @() }
$readHeaders = @{ Authorization = "Bearer $projectReadKey"; "X-Project-Id" = "$($project.id)"; "Cache-Control" = "no-cache" }
Check "a read key can query the heatmap" ((Send $plain POST "$api/query/heatmap" $readBody $readHeaders).Status -eq 200)
Check "a read key cannot change the switch -> 403" ((Send $plain PUT "$api/project/autocapture" @{ enabled = $false } $readHeaders).Status -eq 403)

Check "the test project is deleted" ((Send $owner DELETE "$api/project" @{ confirm = $project.name } $np).Status -eq 202)
if ($script:failed -eq 0) { Write-Host "`nPASSED: all $script:checks heatmap checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed of $script:checks checks failed" -ForegroundColor Red; exit 1 }
