$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$ingestion = "http://localhost:8000"
$reco = "http://localhost:8002"
$ingestionContainer = "http://ingestion:8000"
$recommenderContainer = "http://recommender:8002"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$tag = "m" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$projectName = "Mobile Test $tag"
$flagKey = "mobile-$tag"
$script:projectId = 1
$script:failed = 0

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.CookieContainer = New-Object System.Net.CookieContainer
$session = New-Object System.Net.Http.HttpClient($handler)
$plain = New-Object System.Net.Http.HttpClient

function Send($client, [string]$method, [string]$url, $body = $null, [hashtable]$headers = @{}) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), $url)
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($null -ne $body) {
        $text = if ($body -is [string]) { $body } else { ConvertTo-Json $body -Depth 10 -Compress }
        $req.Content = New-Object System.Net.Http.StringContent($text, [Text.Encoding]::UTF8, "application/json")
    }
    $r = $client.SendAsync($req).Result
    $t = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $t; Json = $(if ($t) { try { $t | ConvertFrom-Json } catch { $null } } else { $null }) }
}

function S([string]$method, [string]$path, $body = $null) {
    Send $session $method "$api$path" $body @{ "X-Project-Id" = "$script:projectId" }
}

function Day([DateTime]$d) { $d.ToString("yyyy-MM-dd") }

function Total([string]$event, $filters, [DateTime]$from, [DateTime]$to) {
    $body = @{ series = @(@{ event = $event; metric = "total" }); filters = @($filters); date_from = (Day $from); date_to = (Day $to) }
    $r = S POST "/query/trends" $body
    if ($r.Status -ne 200) { return -1 }
    return [int]$r.Json.results[0].total
}

function Unique([string]$event, $filters, [DateTime]$from, [DateTime]$to) {
    $body = @{ series = @(@{ event = $event; metric = "unique_users" }); filters = @($filters); date_from = (Day $from); date_to = (Day $to) }
    $r = S POST "/query/trends" $body
    if ($r.Status -ne 200) { return -1 }
    return [int]$r.Json.results[0].total
}

function FlagValue([string]$key) {
    if ($null -eq $script:probe -or $null -eq $script:probe.Json -or $null -eq $script:probe.Json.flags) { return $null }
    return $script:probe.Json.flags.$key
}

function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        if (& $cond) { return $true }
        Start-Sleep 5
    } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}

$login = '{"email":"' + $envValues.ADMIN_EMAIL + '","password":"' + $envValues.ADMIN_PASSWORD + '"}'
if ((Send $session POST "$api/auth/login" $login).Status -ne 200) { throw "login failed (rate limited? wait a minute)" }

$created = $null
$now = [DateTime]::UtcNow
$from = $now.AddDays(-1)
$to = $now.AddDays(1)
$tagFilter = @(@{ property = "tag"; op = "eq"; value = $tag })

try {
    Write-Host "`n1) New project and flag (tag: $tag)"
    $created = (S POST "/projects" @{ name = $projectName; timezone = "UTC" }).Json
    if ($null -eq $created -or -not $created.id -or -not $created.public_key) { throw "project creation failed" }
    $script:projectId = [long]$created.id
    $pk = $created.public_key
    Check "a fresh project was created with a public key" ($script:projectId -gt 1 -and $pk -like "pk_*")

    $pingBody = @{ api_key = $pk; batch = @(@{ event = "mobile_ping"; distinct_id = "ping-$tag" }) }
    $ingestReady = WaitFor { (Send $plain POST "$ingestion/capture" $pingBody).Status -eq 202 } 45
    Check "ingestion picks up the new public key" $ingestReady

    $flag = (S POST "/flags" @{ key = $flagKey; name = $flagKey; enabled = $true; rollout_percentage = 100; conditions = @() }).Json
    Check "an enabled flag was created" ($flag -and $flag.key -eq $flagKey -and $flag.enabled)
    $flagsReady = WaitFor {
        $script:probe = Send $plain GET "$reco/flags?api_key=$pk&identity=probe-$tag"
        $script:probe.Status -eq 200 -and $null -ne (FlagValue $flagKey)
    } 45
    Check "the recommender serves the flag" $flagsReady

    Write-Host "`n2) Swift sample"
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $swiftOut = docker run --rm --network reapdeep_default --memory 2g `
        -e "REAPDEEP_API_KEY=$pk" -e "REAPDEEP_HOST=$ingestionContainer" -e "REAPDEEP_RECOMMENDER_HOST=$recommenderContainer" `
        -e "REAPDEEP_TAG=$tag" -e "REAPDEEP_FLAG_KEY=$flagKey" `
        -v "${repo}/sdk:/sdk" -v reapdeep-swift-build:/sdk/ios/.build -v reapdeep-swiftpm:/sdk/ios/.swiftpm `
        -w /sdk/ios swift:6.0-noble swift run ReapDeepSample 2>&1
    $swiftCode = $LASTEXITCODE
    $ErrorActionPreference = $previousErrorAction
    $swiftLine = @($swiftOut | Where-Object { $_ -like '{*' })[-1]
    $swiftResult = if ($swiftLine) { $swiftLine | ConvertFrom-Json } else { $null }
    Check "the Swift sample completed -> $swiftLine" ($swiftCode -eq 0 -and $swiftResult -and $swiftResult.lib -eq "reapdeep-ios" -and $swiftResult.tag -eq $tag)

    Write-Host "`n3) Kotlin sample"
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $kotlinOut = docker run --rm --network reapdeep_default --memory 1536m -e "GRADLE_OPTS=-Xmx768m" `
        -e "REAPDEEP_API_KEY=$pk" -e "REAPDEEP_HOST=$ingestionContainer" -e "REAPDEEP_RECOMMENDER_HOST=$recommenderContainer" `
        -e "REAPDEEP_TAG=$tag" -e "REAPDEEP_FLAG_KEY=$flagKey" `
        -v "${repo}/sdk:/sdk" -v reapdeep-gradle-home:/home/gradle/.gradle -w /sdk/android `
        gradle:8.10.2-jdk17 gradle :sample:run --no-daemon --console=plain 2>&1
    $kotlinCode = $LASTEXITCODE
    $ErrorActionPreference = $previousErrorAction
    $kotlinLine = @($kotlinOut | Where-Object { $_ -like '{*' })[-1]
    $kotlinResult = if ($kotlinLine) { $kotlinLine | ConvertFrom-Json } else { $null }
    Check "the Kotlin sample completed -> $kotlinLine" ($kotlinCode -eq 0 -and $kotlinResult -and $kotlinResult.lib -eq "reapdeep-android" -and $kotlinResult.tag -eq $tag)

    Write-Host "`n4) Ingested events"
    $firstReady = WaitFor { (Total "mobile_e2e_1" $tagFilter $from $to) -eq 2 } 90
    $identifyReady = WaitFor { (Total '$identify' @() $from $to) -eq 2 } 60
    Check "both samples' events reached StarRocks" ($firstReady -and $identifyReady)
    $eventCount = 0
    foreach ($index in 1..5) { $eventCount += Total "mobile_e2e_$index" $tagFilter $from $to }
    $eventCount += Total '$screen' $tagFilter $from $to
    Check "both samples stored six tagged events (5 captures + screen) -> $eventCount" ($eventCount -eq 12)

    $identify = Total '$identify' @() $from $to
    Check "both samples sent identify -> $identify" ($identify -eq 2)

    $iosEvents = Total "mobile_e2e_1" (@($tagFilter) + @(@{ property = '$lib'; op = "eq"; value = "reapdeep-ios" })) $from $to
    $androidEvents = Total "mobile_e2e_1" (@($tagFilter) + @(@{ property = '$lib'; op = "eq"; value = "reapdeep-android" })) $from $to
    Check "each sample sets its lib value -> iOS $iosEvents / Android $androidEvents" ($iosEvents -eq 1 -and $androidEvents -eq 1)

    $iosOs = Total "mobile_e2e_1" (@($tagFilter) + @(@{ property = '$os'; op = "eq"; value = "iOS" })) $from $to
    $androidOs = Total "mobile_e2e_1" (@($tagFilter) + @(@{ property = '$os'; op = "eq"; value = "Android" })) $from $to
    $iosDevice = Total "mobile_e2e_1" (@($tagFilter) + @(@{ property = '$lib'; op = "eq"; value = "reapdeep-ios" }) + @(@{ property = '$device_type'; op = "eq"; value = "Mobile" })) $from $to
    $androidDevice = Total "mobile_e2e_1" (@($tagFilter) + @(@{ property = '$lib'; op = "eq"; value = "reapdeep-android" }) + @(@{ property = '$device_type'; op = "eq"; value = "Mobile" })) $from $to
    Check "os and device columns are filled -> iOS $iosOs / Android $androidOs / Mobile $iosDevice-$androidDevice" ($iosOs -eq 1 -and $androidOs -eq 1 -and $iosDevice -eq 1 -and $androidDevice -eq 1)

    $merged = WaitFor { (Unique "mobile_e2e_1" $tagFilter $from $to) -eq 1 } 90
    Check "anonymous and identified events merge into one person" $merged

    $iosExposure = WaitFor { (Total '$feature_flag_called' (@(@{ property = '$feature_flag'; op = "eq"; value = $flagKey }) + @(@{ property = '$lib'; op = "eq"; value = "reapdeep-ios" })) $from $to) -eq 1 } 60
    $androidExposure = WaitFor { (Total '$feature_flag_called' (@(@{ property = '$feature_flag'; op = "eq"; value = $flagKey }) + @(@{ property = '$lib'; op = "eq"; value = "reapdeep-android" })) $from $to) -eq 1 } 60
    Check "one exposure per sample -> iOS $iosExposure / Android $androidExposure" ($iosExposure -and $androidExposure)
}
finally {
    if ($null -ne $created -and $script:projectId -gt 1) {
        $deleted = S DELETE "/project" @{ confirm = $projectName }
        Check "the test project was deleted" ($deleted.Status -eq 202)
    }
}

if ($script:failed -eq 0) { Write-Host "`nPASSED: mobile SDK checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
