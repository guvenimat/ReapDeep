$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$tag = "rg" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$euName = "Region EU $tag"
$usName = "Region US $tag"
$script:failed = 0
$script:euProject = $null
$script:usProject = $null

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}
function New-Client {
    $h = New-Object System.Net.Http.HttpClientHandler
    $h.CookieContainer = New-Object System.Net.CookieContainer
    New-Object System.Net.Http.HttpClient($h)
}
function Send($client, [string]$method, [string]$path, [string]$body = $null, [hashtable]$headers = @{ "X-Project-Id" = "1" }) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$api$path")
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function Login($client, [string]$email, [string]$password) {
    (Send $client POST "/auth/login" ('{"email":"' + $email + '","password":"' + $password + '"}')).Status
}
function Capture([string]$publicKey, [string]$batchJson) {
    $content = New-Object System.Net.Http.StringContent(('{"api_key":"' + $publicKey + '","batch":' + $batchJson + '}'), [Text.Encoding]::UTF8, "text/plain")
    $r = $plain.PostAsync("http://localhost:8000/capture", $content).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function Recommend([string]$publicKey) {
    $r = $plain.GetAsync("http://localhost:8002/recommend?api_key=$publicKey&limit=1").Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function WaitFor($action, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        $result = & $action
        if ($result.Status -ne 401 -and $result.Status -ne 503) { return $result }
        Start-Sleep -Seconds 3
    } until ((Get-Date) -gt $deadline)
    return & $action
}

$owner = New-Client
$plain = New-Object System.Net.Http.HttpClient
if ((Login $owner $envValues.ADMIN_EMAIL $envValues.ADMIN_PASSWORD) -ne 200) { throw "owner login failed (rate limited? wait a minute)" }

try {
    Write-Host "`n1) Projects with a data region"
    $invalid = Send $owner POST "/projects" (@{ name = "Region Mars $tag"; data_region = "mars" } | ConvertTo-Json -Compress)
    Check "an unknown data_region -> 400 project.invalid_data_region ($($invalid.Json.code))" ($invalid.Status -eq 400 -and $invalid.Json.code -eq "project.invalid_data_region")
    $script:euProject = (Send $owner POST "/projects" (@{ name = $euName } | ConvertTo-Json -Compress)).Json
    Check "a project without data_region defaults to eu" ($script:euProject.id -and $script:euProject.data_region -eq "eu")
    $script:usProject = (Send $owner POST "/projects" (@{ name = $usName; data_region = "us" } | ConvertTo-Json -Compress)).Json
    Check "a project with data_region us is created in us" ($script:usProject.id -and $script:usProject.data_region -eq "us")
    $euId = $script:euProject.id
    $usId = $script:usProject.id
    $eu = @{ "X-Project-Id" = "$euId" }
    $us = @{ "X-Project-Id" = "$usId" }

    Write-Host "`n2) /auth/me carries the regions"
    $me = (Send $owner GET "/auth/me").Json
    $euListed = $me.projects | Where-Object { $_.id -eq $euId }
    $usListed = $me.projects | Where-Object { $_.id -eq $usId }
    Check "current_region is eu" ($me.current_region -eq "eu")
    Check "both projects are listed with their regions" ($euListed.data_region -eq "eu" -and $usListed.data_region -eq "us")

    Write-Host "`n3) The Query API guard"
    $control = Send $owner GET "/project" -headers $us
    Check "GET /project works from any region -> 200 $($control.Json.data_region)" ($control.Status -eq 200 -and $control.Json.data_region -eq "us")
    $blocked = Send $owner POST "/query/trends" '{"series":[{"event":"$pageview"}]}' -headers $us
    Check "analytics for the US project -> 421 project.wrong_region" ($blocked.Status -eq 421 -and $blocked.Json.error.code -eq "project.wrong_region")
    Check "the 421 body points at the US region" ($blocked.Json.region -eq "us" -and $blocked.Json.dashboard_url -eq "https://us.app.reapdeep.test" -and $blocked.Json.ingest_url -eq "https://us.ingest.reapdeep.test")
    Check "GET /members works from any region -> 200" ((Send $owner GET "/members" -headers $us).Status -eq 200)
    Check "the EU project's analytics call -> 200" ((Send $owner POST "/query/trends" '{"series":[{"event":"$pageview"}]}' -headers $eu).Status -eq 200)

    Write-Host "`n4) Ingestion routes by region"
    $probe = '[{"event":"region_probe_' + $tag + '","distinct_id":"region_probe_' + $tag + '"}]'
    $usCapture = WaitFor { Capture $script:usProject.public_key $probe } 60
    Check "the US public key -> 421 with the US ingest host" ($usCapture.Status -eq 421 -and $usCapture.Json.region -eq "us" -and $usCapture.Json.ingest_url -eq "https://us.ingest.reapdeep.test")
    $euCapture = WaitFor { Capture $script:euProject.public_key $probe } 60
    Check "the EU public key -> 202" ($euCapture.Status -eq 202)

    Write-Host "`n5) The Recommender routes by region"
    $usRecommend = WaitFor { Recommend $script:usProject.public_key } 60
    Check "the US public key -> 421 with the US recommender host" ($usRecommend.Status -eq 421 -and $usRecommend.Json.region -eq "us" -and $usRecommend.Json.recommender_url -eq "https://us.recommend.reapdeep.test")

    Write-Host "`n6) The region is immutable"
    Send $owner PATCH "/project" '{"data_region":"eu"}' -headers $us | Out-Null
    $after = Send $owner GET "/project" -headers $us
    Check "PATCH /project cannot move the US project to eu" ($after.Status -eq 200 -and $after.Json.data_region -eq "us")
}
finally {
    Write-Host "`n7) Cleanup"
    if ($script:euProject) {
        $deleted = Send $owner DELETE "/project" (@{ confirm = $euName } | ConvertTo-Json -Compress) -headers @{ "X-Project-Id" = "$($script:euProject.id)" }
        Check "the EU test project is deleted -> 202" ($deleted.Status -eq 202)
    }
    if ($script:usProject) {
        $deleted = Send $owner DELETE "/project" (@{ confirm = $usName } | ConvertTo-Json -Compress) -headers @{ "X-Project-Id" = "$($script:usProject.id)" }
        Check "the US test project is deleted -> 202" ($deleted.Status -eq 202)
    }
}

if ($script:failed -eq 0) { Write-Host "`nPASSED: all data region checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
