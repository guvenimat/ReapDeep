$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$readKey = $envValues.READ_API_KEY
$api = "http://localhost:8001/api/v1"
$tag = "dr" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$projectName = "Retention test $tag"
$script:failed = 0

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
function Capture([string]$batchJson) {
    $content = New-Object System.Net.Http.StringContent(('{"api_key":"' + $publicKey + '","batch":' + $batchJson + '}'), [Text.Encoding]::UTF8, "text/plain")
    $r = $ingest.PostAsync("http://localhost:8000/capture", $content).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { $text | ConvertFrom-Json } else { $null }) }
}
function At([int]$daysAgo) { [DateTime]::UtcNow.AddDays(-$daysAgo).ToString("yyyy-MM-ddTHH:mm:ssZ") }
function StarRocks([string]$sql) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    $out = & docker compose exec -T starrocks mysql "--host=127.0.0.1" "--port=9030" "--user=root" -N -e $sql 2>&1 | Out-String
    $ErrorActionPreference = $prev
    $out.Trim()
}
function Postgres([string]$sql) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    $out = & docker compose exec -T postgres psql -U reapdeep -d reapdeep -tAc $sql 2>&1 | Out-String
    $ErrorActionPreference = $prev
    $out.Trim()
}
function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep -Seconds 3 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}
function EventCount([string]$distinctId) { StarRocks "SELECT count(*) FROM analytics.events WHERE project_id = $projectId AND distinct_id = '$distinctId'" }

$owner = New-Client
if ((Login $owner $envValues.ADMIN_EMAIL $envValues.ADMIN_PASSWORD) -ne 200) { throw "owner login failed (rate limited? wait a minute)" }
$keyClient = New-Object System.Net.Http.HttpClient
$ingest = New-Object System.Net.Http.HttpClient

Write-Host "`n1) Test project"
$r = Send $owner POST "/projects" (@{ name = $projectName } | ConvertTo-Json -Compress)
Check "owner creates a project -> 201" ($r.Status -eq 201)
$projectId = $r.Json.id
$publicKey = $r.Json.public_key
$np = @{ "X-Project-Id" = "$projectId" }
Check "the new project keeps events for 365 days" ($r.Json.retention_days -eq 365)

Write-Host "`n2) Historical events"
$old = "old_$tag"; $new = "new_$tag"
$batch = '[{"event":"retention_' + $tag + '","distinct_id":"' + $old + '","timestamp":"' + (At 40) + '"},{"event":"retention_' + $tag + '","distinct_id":"' + $new + '","timestamp":"' + (At 10) + '"}]'
$captured = Capture $batch
$deadline = (Get-Date).AddSeconds(45)
while ($captured.Status -ne 202 -and (Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 3
    $captured = Capture $batch
}
Check "ingestion accepts both historical events -> 202" ($captured.Status -eq 202 -and $captured.Json.accepted -eq 2)
Check "both events reach StarRocks" (WaitFor { (EventCount $old) -eq 1 -and (EventCount $new) -eq 1 } 120)

Write-Host "`n3) Access and validation"
$detail = Send $owner GET "/project" -headers $np
Check "GET /project shows retention_days 365" ($detail.Status -eq 200 -and $detail.Json.retention_days -eq 365)
Check "a read key cannot change the retention of project 1 -> 403" ((Send $keyClient PUT "/project/retention" '{"retention_days":30}' -headers @{ Authorization = "Bearer $readKey"; "X-Project-Id" = "1" }).Status -eq 403)
$invalid = Send $owner PUT "/project/retention" '{"retention_days":45}' -headers $np
Check "an invalid value is rejected with its catalog code -> $($invalid.Json.code)" ($invalid.Status -eq 400 -and $invalid.Json.code -eq "project.invalid_retention_days")
$unconfirmed = Send $owner PUT "/project/retention" '{"retention_days":30}' -headers $np
Check "shortening without the project name -> 400 $($unconfirmed.Json.code)" ($unconfirmed.Status -eq 400 -and $unconfirmed.Json.code -eq "project.retention_confirmation_required")
$wrong = Send $owner PUT "/project/retention" (@{ retention_days = 30; confirm = "wrong" } | ConvertTo-Json -Compress) -headers $np
Check "shortening with a wrong name -> 400" ($wrong.Status -eq 400 -and $wrong.Json.code -eq "project.retention_confirmation_required")
$shortened = Send $owner PUT "/project/retention" (@{ retention_days = 30; confirm = $projectName } | ConvertTo-Json -Compress) -headers $np
Check "shortening to 30 days with the name -> 200" ($shortened.Status -eq 200 -and $shortened.Json.retention_days -eq 30)

Write-Host "`n4) The worker applies the new floor"
$expectedFloor = (Get-Date).ToUniversalTime().Date.AddDays(-30).ToString("yyyy-MM-dd")
$floorApplied = WaitFor { (EventCount $old) -eq 0 -and (Postgres "SELECT deleted_before FROM project_retention_runs WHERE project_id = $projectId") -eq $expectedFloor } 180
Check "the 40-day-old event is deleted and the floor $expectedFloor is recorded" $floorApplied
Check "the 10-day-old event is kept" ((EventCount $new) -eq 1)

Write-Host "`n5) Ingestion enforces the project age limit"
Start-Sleep -Seconds 35
$late = "late_$tag"; $fresh = "fresh_$tag"
$batch = '[{"event":"retention_' + $tag + '","distinct_id":"' + $late + '","timestamp":"' + (At 40) + '"},{"event":"retention_' + $tag + '","distinct_id":"' + $fresh + '","timestamp":"' + (At 5) + '"}]'
$after = Capture $batch
Check "a 40-day-old event is now rejected and a 5-day-old one accepted (accepted $($after.Json.accepted), rejected $($after.Json.rejected))" ($after.Status -eq 202 -and $after.Json.accepted -eq 1 -and $after.Json.rejected -eq 1)
Check "the accepted event reaches StarRocks" (WaitFor { (EventCount $fresh) -eq 1 } 120)
Check "the rejected event never reaches StarRocks" ((EventCount $late) -eq 0)

Write-Host "`n6) Extending needs no confirmation"
$extended = Send $owner PUT "/project/retention" '{"retention_days":90}' -headers $np
Check "extending to 90 days without confirm -> 200" ($extended.Status -eq 200 -and $extended.Json.retention_days -eq 90)

Write-Host "`n7) Cleanup"
$deleted = Send $owner DELETE "/project" (@{ confirm = $projectName } | ConvertTo-Json -Compress) -headers $np
Check "the test project is deleted -> 202" ($deleted.Status -eq 202)

if ($script:failed -eq 0) { Write-Host "`nPASSED: all data retention checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
