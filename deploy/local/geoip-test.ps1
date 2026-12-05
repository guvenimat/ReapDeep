$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$database = Join-Path $PSScriptRoot "geoip\dbip-country-lite.mmdb"
if (-not (Test-Path $database)) {
    Write-Host "SKIPPED: $database is missing. Run deploy/local/geoip-download.ps1 first." -ForegroundColor Yellow
    exit 0
}

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$ingestion = "http://localhost:8000"
$tag = "geo" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$script:failed = 0
$script:checks = 0

function Check($desc, $cond) {
    $script:checks++
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.CookieContainer = New-Object System.Net.CookieContainer
$owner = New-Object System.Net.Http.HttpClient($handler)
$plain = New-Object System.Net.Http.HttpClient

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
    $t = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $t; Json = $(if ($t) { try { $t | ConvertFrom-Json } catch { $null } } else { $null }) }
}

function Batch([string]$key, $events) {
    Send $plain POST "$ingestion/batch" (ConvertTo-Json @{ batch = @($events) } -Depth 10 -Compress) @{ Authorization = "Bearer $key" }
}

function Day([DateTime]$d) { $d.ToString("yyyy-MM-dd") }

function CountryOf($event) {
    if ($null -eq $event -or $null -eq $event.properties) { return $null }
    $prop = $event.properties.PSObject.Properties['$country_code']
    if ($prop) { return [string]$prop.Value }
    return $null
}

$login = '{"email":"' + $envValues.ADMIN_EMAIL + '","password":"' + $envValues.ADMIN_PASSWORD + '"}'
if ((Send $owner POST "$api/auth/login" $login).Status -ne 200) { throw "login failed (rate limited? wait a minute)" }

Write-Host "`n1) Test project and server key (tag: $tag)"
$project = (Send $owner POST "$api/projects" @{ name = "GeoIP $tag"; timezone = "Europe/Istanbul" } @{ "X-Project-Id" = "1" }).Json
if (-not $project.id) { throw "could not create the test project" }
$h = @{ "X-Project-Id" = "$($project.id)" }
$key = (Send $owner POST "$api/api-keys" @{ name = "Geo server $tag"; scope = "server" } $h).Json.key
Check "a server key is created for the project" ($key -like "sk_*")

$pingDeadline = (Get-Date).AddSeconds(45)
do {
    $ping = Batch $key @(@{ event = "geo_ping"; distinct_id = "geo-ping-$tag" })
    if ($ping.Status -eq 202) { break }
    Start-Sleep 2
} until ((Get-Date) -gt $pingDeadline)
Check "ingestion picks up the new server key" ($ping.Status -eq 202)

$now = [DateTime]::UtcNow
$at = $now.AddMinutes(-5).ToString("o")
$events = @(
    @{ event = "geo_us"; distinct_id = "geo-us-$tag"; event_id = "geo-us-$tag"; timestamp = $at; properties = @{ tag = $tag; '$ip' = "8.8.8.8" } },
    @{ event = "geo_dns"; distinct_id = "geo-dns-$tag"; event_id = "geo-dns-$tag"; timestamp = $at; properties = @{ tag = $tag; '$ip' = "1.1.1.1" } },
    @{ event = "geo_client"; distinct_id = "geo-client-$tag"; event_id = "geo-client-$tag"; timestamp = $at; properties = @{ tag = $tag; '$ip' = "8.8.8.8"; '$country_code' = "DE" } },
    @{ event = "geo_private"; distinct_id = "geo-private-$tag"; event_id = "geo-private-$tag"; timestamp = $at; properties = @{ tag = $tag; '$ip' = "10.0.0.1" } },
    @{ event = '$pageview'; distinct_id = "geo-web-$tag"; event_id = "geo-web-$tag"; timestamp = $at; properties = @{ tag = $tag; '$ip' = "8.8.8.8"; '$session_id' = "geo-s-$tag"; '$pathname' = "/geo-$tag"; '$current_url' = "https://shop.example/geo-$tag" } }
)
$sent = Batch $key $events
Check "the batch is accepted" ($sent.Status -eq 202 -and $sent.Json.accepted -eq 5)

function WaitForEvents {
    $wanted = @("geo-us-$tag", "geo-dns-$tag", "geo-client-$tag", "geo-private-$tag", "geo-web-$tag")
    $found = @{}
    $deadline = (Get-Date).AddSeconds(60)
    do {
        $r = Send $owner GET "$api/events?limit=50" $null $h
        if ($r.Status -eq 200) {
            $events = @($r.Json.events)
            foreach ($d in $wanted) {
                $e = @($events | Where-Object { $_.distinct_id -eq $d })[0]
                if ($e) { $found[$d] = $e }
            }
            if ($found.Count -eq $wanted.Count) { break }
        }
        Start-Sleep 2
    } until ((Get-Date) -gt $deadline)
    return $found
}

Write-Host "`n2) Stored properties"
$found = WaitForEvents
$us = $found["geo-us-$tag"]
$dns = $found["geo-dns-$tag"]
$client = $found["geo-client-$tag"]
$private = $found["geo-private-$tag"]
$usCode = CountryOf $us
$dnsCode = CountryOf $dns
Check "the US event is in StarRocks" ($null -ne $us)
Check "8.8.8.8 resolves to US" ($usCode -eq "US")
Check "the stored IP is anonymized while the lookup used the raw address" ($us.columns.ip -eq "8.8.8.0")
Check "1.1.1.1 gets a two-letter country ($dnsCode)" ($dnsCode -and $dnsCode -match '^[A-Z]{2}$')
Check "a valid client country wins over the lookup" ((CountryOf $client) -eq "DE")
Check "a private IP gets no country" ([string]::IsNullOrEmpty((CountryOf $private)))

Write-Host "`n3) Trends breakdown"
$from = Day (Get-Date).AddDays(-1)
$to = Day (Get-Date).AddDays(1)
$trendBody = @{ series = @(@{ event = "geo_us" }); breakdown = @{ scope = "event"; property = '$country_code'; limit = 5 }; date_from = $from; date_to = $to }
$trend = Send $owner POST "$api/query/trends" $trendBody $h
$trendRow = @($trend.Json.results)[0]
Check "the trend breaks the event down by `$country_code ($($trendRow.breakdown_value))" ($trend.Status -eq 200 -and $trendRow.breakdown_value -eq "US" -and $trendRow.total -eq 1)

Write-Host "`n4) Web analytics country"
$webBody = @{ date_from = $from; date_to = $to; filters = @(@{ property = '$pathname'; op = "eq"; value = "/geo-$tag" }) }
$web = Send $owner POST "$api/query/web" $webBody $h
$countryRows = @(@($web.Json.breakdowns | Where-Object { $_.dimension -eq "country" })[0].rows)
$row = @($countryRows)[0]
Check "the web country breakdown uses the first pageview ($($row.value), $($row.sessions) sessions)" ($web.Status -eq 200 -and $row.value -eq "US" -and $row.sessions -eq 1)

Write-Host "`n5) Metadata"
Start-Sleep 15
$metaDeadline = (Get-Date).AddSeconds(30)
do {
    $metaResponse = Send $owner GET "$api/metadata" $null $h
    $meta = $metaResponse.Json
    $countryProps = @()
    if ($metaResponse.Status -eq 200 -and $meta) { $countryProps = @($meta.event_properties | Where-Object { $_.name -eq '$country_code' }) }
    if ($countryProps.Count -lt 1) { Start-Sleep 3 }
} until ($countryProps.Count -ge 1 -or (Get-Date) -gt $metaDeadline)
if ($countryProps.Count -lt 1) { Write-Host "       event properties: $(@($meta.event_properties).name -join ', ')" -ForegroundColor Yellow }
Check "metadata suggests `$country_code as a string" ($countryProps.Count -eq 1 -and $countryProps[0].type -eq "string" -and $meta.event_columns -notcontains '$country_code')

$deleted = Send $owner DELETE "$api/project" @{ confirm = $project.name } $h
Check "the test project is deleted" ($deleted.Status -eq 202)

if ($script:failed -eq 0) { Write-Host "`nPASSED: all $script:checks GeoIP checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed of $script:checks checks failed" -ForegroundColor Red; exit 1 }
