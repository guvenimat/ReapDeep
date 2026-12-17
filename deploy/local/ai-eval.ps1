param([string]$Provider = "deepseek")

$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$ingest = "http://localhost:8000/capture"
$tag = "aieval" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$projectName = "AI eval $tag"
$reportName = "ai-eval-report-" + [DateTime]::UtcNow.ToString("yyyyMMdd-HHmmss") + ".md"
$reportPath = Join-Path $PSScriptRoot $reportName
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$toolProject = Join-Path $repo "tools\ReapDeep.AiEval\ReapDeep.AiEval.csproj"
$datasetPath = Join-Path $repo "tools\ReapDeep.AiEval\query-eval.json"

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.CookieContainer = New-Object System.Net.CookieContainer
$session = New-Object System.Net.Http.HttpClient($handler)
$session.Timeout = [TimeSpan]::FromSeconds(180)
$plain = New-Object System.Net.Http.HttpClient
$plain.Timeout = [TimeSpan]::FromSeconds(60)

function Send($client, [string]$method, [string]$path, $body = $null, [hashtable]$headers = @{ "X-Project-Id" = "1" }) {
    for ($attempt = 0; $attempt -lt 4; $attempt++) {
        $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$api$path")
        foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
        if ($null -ne $body) {
            $textBody = if ($body -is [string]) { $body } else { ConvertTo-Json $body -Depth 10 -Compress }
            $req.Content = New-Object System.Net.Http.StringContent($textBody, [Text.Encoding]::UTF8, "application/json")
        }
        $r = $client.SendAsync($req).Result
        $t = $r.Content.ReadAsStringAsync().Result
        $status = [int]$r.StatusCode
        if ($status -eq 429 -and $attempt -lt 3) {
            $retry = 2
            if ($null -ne $r.Headers.RetryAfter -and $null -ne $r.Headers.RetryAfter.Delta) {
                $retry = [Math]::Max(1, [int][Math]::Ceiling($r.Headers.RetryAfter.Delta.TotalSeconds))
            }
            Start-Sleep $retry
            continue
        }
        return [pscustomobject]@{ Status = $status; Json = $(if ($t) { try { $t | ConvertFrom-Json } catch { $null } } else { $null }) }
    }
}
function S([string]$method, [string]$path, $body = $null) { Send $session $method $path $body @{ "X-Project-Id" = "1" } }
function ProviderBody($enabled, $features, $provider) {
    $base = ([ordered]@{ enabled = $enabled; features = @($features) } | ConvertTo-Json -Depth 6 -Compress)
    $p = if ($null -eq $provider) { "null" } else { ConvertTo-Json -InputObject $provider -Compress }
    return $base.Substring(0, $base.Length - 1) + ',"provider":' + $p + "}"
}
function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep 3 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}

$login = '{"email":"' + $envValues.ADMIN_EMAIL + '","password":"' + $envValues.ADMIN_PASSWORD + '"}'
if ((S POST "/auth/login" $login).Status -ne 200) { throw "login failed (rate limited? wait a minute)" }
$baseProjectResponse = S GET "/project"
if ($baseProjectResponse.Status -ne 200 -or $null -eq $baseProjectResponse.Json) { throw "could not read the current project: HTTP $($baseProjectResponse.Status)" }
$baseProject = $baseProjectResponse.Json
$orgId = [long]$baseProject.organization_id
$orgsResponse = S GET "/platform/organizations"
if ($orgsResponse.Status -ne 200 -or $null -eq $orgsResponse.Json -or $null -eq $orgsResponse.Json.organizations) { throw "could not list platform organizations: HTTP $($orgsResponse.Status)" }
$beforeOrg = @($orgsResponse.Json.organizations | Where-Object { $_.id -eq $orgId })[0]
if ($null -eq $beforeOrg) { throw "organization $orgId is missing from the platform organizations list" }
$aiResponse = S GET "/organization/ai"
if ($aiResponse.Status -ne 200 -or $null -eq $aiResponse.Json) { throw "could not read organization AI settings: HTTP $($aiResponse.Status)" }
$beforeAi = $aiResponse.Json
$newProjectId = $null
$script:programFailed = $false
$restoredProvider = "unknown"

try {
    Write-Host "Creating eval project $projectName in organization $orgId"
    $created = S POST "/projects" @{ name = $projectName; timezone = "UTC" }
    if ($created.Status -ne 201) { throw "could not create eval project: HTTP $($created.Status) $($created.Json.error)" }
    $newProjectId = [long]$created.Json.id
    $publicKey = [string]$created.Json.public_key
    $newHeaders = @{ "X-Project-Id" = "$newProjectId" }

    $allFeatures = @("experiment_explain", "insight_explain", "query", "digest")
    $platform = Send $session PUT "/platform/organizations/$orgId/ai" @{ enabled = $true; features = $allFeatures }
    if ($platform.Status -ne 200) { throw "could not enable platform AI: HTTP $($platform.Status)" }
    $ai = (Send $session GET "/organization/ai" $null $newHeaders).Json
    $providerNames = @($ai.providers | ForEach-Object { $_.name })
    if ($providerNames -notcontains $Provider) { throw "provider '$Provider' is not available; available providers: $($providerNames -join ', ')" }
    $setProvider = Send $session PUT "/organization/ai" (ProviderBody $true $allFeatures $Provider) $newHeaders
    if ($setProvider.Status -ne 200) { throw "could not set eval provider: HTTP $($setProvider.Status) $($setProvider.Json.code)" }

    $events = @("`$pageview", "product_viewed", "add_to_cart", "checkout_started", "purchase", "signup")
    $batch = @()
    foreach ($eventName in $events) {
        $batch += @{
            event = $eventName
            distinct_id = "eval-$tag-1"
            properties = @{
                "`$device_type" = "Mobile"
                "`$browser" = "Chrome"
                country = "TR"
                category = "test"
                price = 100
                plan = "pro"
            }
        }
    }
    $batch += @{
        event = "purchase"
        distinct_id = "eval-$tag-2"
        properties = @{ "`$device_type" = "Desktop"; "`$browser" = "Firefox"; country = "US"; category = "test"; price = 50; plan = "free" }
    }
    $captureBody = @{ api_key = $publicKey; batch = $batch } | ConvertTo-Json -Depth 8 -Compress
    $accepted = $false
    $captureStatus = 0
    $captureDeadline = (Get-Date).AddSeconds(75)
    do {
        $cap = $plain.PostAsync($ingest, (New-Object System.Net.Http.StringContent($captureBody, [Text.Encoding]::UTF8, "text/plain"))).Result
        $captureStatus = [int]$cap.StatusCode
        if ($captureStatus -in 200, 202) { $accepted = $true; break }
        Start-Sleep 3
    } until ((Get-Date) -gt $captureDeadline)
    if (-not $accepted) { throw "ingestion refused the eval events: HTTP $captureStatus" }

    $ready = WaitFor {
        $meta = (Send $session GET "/metadata" $null $newHeaders).Json
        if ($null -eq $meta) { return $false }
        $knownEvents = @($meta.events | ForEach-Object { $_.name })
        $knownColumns = @($meta.event_columns)
        $knownProperties = @($meta.event_properties | ForEach-Object { $_.name })
        if (@($events | Where-Object { $knownEvents -notcontains $_ }).Count -gt 0) { return $false }
        if ($knownColumns -notcontains "`$device_type" -or $knownColumns -notcontains "`$browser") { return $false }
        if (@(@("country", "category", "price", "plan") | Where-Object { $knownProperties -notcontains $_ }).Count -gt 0) { return $false }
        $today = [DateTime]::UtcNow.ToString("yyyy-MM-dd")
        $trend = Send $session POST "/query/trends" @{ series = @(@{ event = "`$pageview"; metric = "total" }); interval = "day"; date_from = $today; date_to = $today } $newHeaders
        return ($trend.Status -eq 200 -and $null -ne $trend.Json -and @($trend.Json.results).Count -gt 0 -and [double]$trend.Json.results[0].total -gt 0)
    } 150
    if (-not $ready) { throw "eval events did not become queryable with the fixed schema in time" }

    $env:AIEVAL_EMAIL = $envValues.ADMIN_EMAIL
    $env:AIEVAL_PASSWORD = $envValues.ADMIN_PASSWORD
    & dotnet run --project $toolProject -c Release -- --base-url $api --project-id "$newProjectId" --dataset $datasetPath --report $reportPath
    if ($LASTEXITCODE -ne 0) { $script:programFailed = $true; throw "AI eval program failed with exit code $LASTEXITCODE" }
}
finally {
    Remove-Item Env:\AIEVAL_PASSWORD -ErrorAction SilentlyContinue
    Remove-Item Env:\AIEVAL_EMAIL -ErrorAction SilentlyContinue
    $restoreHeaders = @{ "X-Project-Id" = "$(if ($null -ne $newProjectId) { $newProjectId } else { 1 })" }
    if ($null -ne $beforeAi) {
        try {
            $restored = Send $session PUT "/organization/ai" (ProviderBody $beforeAi.enabled @($beforeAi.features) $beforeAi.provider_choice) $restoreHeaders
            if ($restored.Status -eq 200 -and $null -ne $restored.Json) {
                $restoredProvider = if ($restored.Json.provider) { [string]$restored.Json.provider } else { "platform default" }
            }
        }
        catch { Write-Host "Could not restore customer AI settings: $($_.Exception.Message)" }
    }
    if ($null -ne $beforeOrg) {
        try {
            $null = Send $session PUT "/platform/organizations/$orgId/ai" @{ enabled = $beforeOrg.ai_enabled; features = @($beforeOrg.ai_features) }
        }
        catch { Write-Host "Could not restore platform AI settings: $($_.Exception.Message)" }
    }
    if ($null -ne $newProjectId) {
        try {
            $deleted = Send $session DELETE "/project" @{ confirm = $projectName } $restoreHeaders
            if ($deleted.Status -notin 202, 200) { Write-Host "Could not delete eval project: HTTP $($deleted.Status)" }
        }
        catch { Write-Host "Could not delete eval project: $($_.Exception.Message)" }
    }
    Write-Host "Restored provider: $restoredProvider"
}

if ($script:programFailed) { exit 1 }
if (Test-Path $reportPath) { Write-Host "Report: $reportPath" }
