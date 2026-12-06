$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$ingestUrl = "http://localhost:8000/capture"
$tag = "dq" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$projectName = "Data quality $tag"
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
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $text; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function Login($client, [string]$email, [string]$password) {
    (Send $client POST "/auth/login" ('{"email":"' + $email + '","password":"' + $password + '"}')).Status
}
function Capture([string]$batchJson) {
    $content = New-Object System.Net.Http.StringContent(('{"api_key":"' + $publicKey + '","batch":' + $batchJson + '}'), [Text.Encoding]::UTF8, "text/plain")
    $r = $ingest.PostAsync($ingestUrl, $content).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { $text | ConvertFrom-Json } else { $null }) }
}
function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep -Seconds 3 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}
function Postgres([string]$sql) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    $out = & docker compose exec -T postgres psql -U reapdeep -d reapdeep -tAc $sql 2>&1 | Out-String
    $ErrorActionPreference = $prev
    $out.Trim()
}
function ContainsAny([string]$text, [string[]]$values) {
    foreach ($v in $values) { if ($text -match [regex]::Escape($v)) { return $true } }
    return $false
}
function Tckn([string]$firstNine) {
    $odd = 0; $even = 0
    for ($i = 0; $i -lt 9; $i += 2) { $odd += [int][string]$firstNine[$i] }
    for ($i = 1; $i -lt 8; $i += 2) { $even += [int][string]$firstNine[$i] }
    $tenth = (($odd * 7 - $even) % 10 + 10) % 10
    $sum = 0
    foreach ($c in $firstNine.ToCharArray()) { $sum += [int][string]$c }
    $sum += $tenth
    return $firstNine + $tenth + ($sum % 10)
}

$email = "qa.user@example.com"
$phone = "+90 100 000 00 01"
$card = "4111 1111 1111 1111"
$nationalId = Tckn "100000001"
$rawValues = @($email, $phone, $card, $nationalId)

$owner = New-Client
$ingest = New-Object System.Net.Http.HttpClient
if ((Login $owner $envValues.ADMIN_EMAIL $envValues.ADMIN_PASSWORD) -ne 200) { throw "owner login failed (rate limited? wait a minute)" }

Write-Host "`n1) Test project"
$r = Send $owner POST "/projects" (@{ name = $projectName } | ConvertTo-Json -Compress)
Check "owner creates a project -> 201" ($r.Status -eq 201)
$projectId = $r.Json.id
$publicKey = $r.Json.public_key
$np = @{ "X-Project-Id" = "$projectId" }
Check "the new project has the sensitive data check on" ($r.Json.sensitive_data_scan -eq $true)

Write-Host "`n2) Ingest events and values"
$batch = '[{"event":"sign_up","distinct_id":"dq-a-' + $tag + '","properties":{"qa_amount":5,"qa_contact":"' + $email + '","qa_card":"' + $card + '","qa_national_id":"' + $nationalId + '","$set":{"qa_phone":"' + $phone + '"}}},' +
    '{"event":"signup","distinct_id":"dq-b-' + $tag + '","properties":{"qa_amount":"5"}}]'
$captured = Capture $batch
$deadline = (Get-Date).AddSeconds(60)
while ($captured.Status -ne 202 -and (Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 3
    $captured = Capture $batch
}
Check "ingestion accepts the test events -> 202" ($captured.Status -eq 202 -and $captured.Json.accepted -eq 2)

Write-Host "`n3) Definitions, similar names and type conflicts"
$script:schema = $null
$script:pair = $null
$script:conflict = $null
$found = WaitFor {
    $script:schema = Send $owner GET "/data-quality/schema" $null $np
    if ($script:schema.Status -ne 200) { return $false }
    $script:pair = @($script:schema.Json.similar_events | Where-Object { ($_.a -eq "sign_up" -and $_.b -eq "signup") -or ($_.a -eq "signup" -and $_.b -eq "sign_up") }) | Select-Object -First 1
    $script:conflict = @($script:schema.Json.type_conflicts | Where-Object { $_.name -eq "qa_amount" }) | Select-Object -First 1
    return ($null -ne $script:pair -and $null -ne $script:conflict)
} 60
Check "similar pair sign_up/signup is reported with same_normalized_name" ($found -and $script:pair.reason -eq "same_normalized_name")
Check "qa_amount is reported as a type conflict (number and string)" ($found -and (@($script:conflict.types) -contains "number") -and (@($script:conflict.types) -contains "string"))

Write-Host "`n4) Sensitive findings"
$script:findings = $null
$found = WaitFor {
    $script:findings = Send $owner GET "/data-quality/sensitive" $null $np
    if ($script:findings.Status -ne 200) { return $false }
    return (@($script:findings.Json.findings).Count -ge 4)
} 60
$list = @($script:findings.Json.findings)
$emailFinding = @($list | Where-Object { $_.scope -eq "event" -and $_.property -eq "qa_contact" -and $_.kind -eq "email" }) | Select-Object -First 1
$phoneFinding = @($list | Where-Object { $_.scope -eq "person" -and $_.property -eq "qa_phone" -and $_.kind -eq "phone" }) | Select-Object -First 1
$cardFinding = @($list | Where-Object { $_.scope -eq "event" -and $_.property -eq "qa_card" -and $_.kind -eq "card" }) | Select-Object -First 1
$nationalFinding = @($list | Where-Object { $_.scope -eq "event" -and $_.property -eq "qa_national_id" -and $_.kind -eq "national_id" }) | Select-Object -First 1
Check "email in an event property is reported" ($null -ne $emailFinding)
Check "phone in a $set person property is reported" ($null -ne $phoneFinding)
Check "card number (Luhn) is reported" ($null -ne $cardFinding)
Check "national id (TCKN checksum) is reported" ($null -ne $nationalFinding)

$notifications = Send $owner GET "/notifications?limit=100" $null $np
$sensitiveNotifications = @($notifications.Json.notifications | Where-Object { $_.kind -eq "sensitive_data" })
Check "exactly one sensitive_data notification per finding" ($sensitiveNotifications.Count -eq $list.Count -and $sensitiveNotifications.Count -ge 4)
Check "no API response contains a raw value" (-not (ContainsAny ($script:findings.Text + $script:schema.Text + $notifications.Text) $rawValues))
$rows = Postgres "SELECT COALESCE(json_agg(row_to_json(f))::text, '[]') FROM sensitive_data_findings f WHERE project_id = $projectId"
Check "the findings table does not store raw values" (-not (ContainsAny $rows $rawValues))
Check "the findings table only stores names, kinds and counts" ($rows -match 'qa_contact' -and $rows -match 'email' -and $rows -match 'qa_phone')

Write-Host "`n5) Descriptions"
$put = Send $owner PUT "/definitions/events/sign_up/description" '{"description":"A new account was created"}' $np
Check "an editor can save an event description -> 204" ($put.Status -eq 204)
$meta = Send $owner GET "/metadata" $null $np
$event = @($meta.Json.events | Where-Object { $_.name -eq "sign_up" }) | Select-Object -First 1
Check "metadata returns the saved event description" ($event.description -eq "A new account was created")
$putProperty = Send $owner PUT "/definitions/properties/person/qa_phone/description" '{"description":"Contact phone"}' $np
$meta = Send $owner GET "/metadata" $null $np
$property = @($meta.Json.person_properties | Where-Object { $_.name -eq "qa_phone" }) | Select-Object -First 1
Check "metadata returns the saved person property description" ($putProperty.Status -eq 204 -and $property.description -eq "Contact phone")
$tooLong = Send $owner PUT "/definitions/events/sign_up/description" ('{"description":"' + ('x' * 501) + '"}') $np
Check "a description longer than 500 -> 400 data_quality.description_too_long" ($tooLong.Status -eq 400 -and $tooLong.Json.code -eq "data_quality.description_too_long")
$missing = Send $owner PUT "/definitions/events/does_not_exist/description" '{"description":"x"}' $np
Check "an unknown event -> 404 data_quality.event_not_found" ($missing.Status -eq 404 -and $missing.Json.code -eq "data_quality.event_not_found")

Write-Host "`n6) Dismiss"
$dismissed = Send $owner DELETE "/data-quality/sensitive/$($emailFinding.id)" $null $np
$afterDismiss = Send $owner GET "/data-quality/sensitive" $null $np
Check "dismissing the email finding removes it -> 204" ($dismissed.Status -eq 204)
Check "the dismissed finding is gone" (@($afterDismiss.Json.findings | Where-Object { $_.id -eq $emailFinding.id }).Count -eq 0)
$dismissMissing = Send $owner DELETE "/data-quality/sensitive/999999999" $null $np
Check "dismissing an unknown finding -> 404" ($dismissMissing.Status -eq 404)

Write-Host "`n7) Turning the scan off"
$off = Send $owner PATCH "/project" '{"sensitive_data_scan":false}' $np
Check "the owner can turn the sensitive data check off" ($off.Status -eq 200 -and $off.Json.sensitive_data_scan -eq $false)
Start-Sleep -Seconds 35
$offEmail = "qa.off.$tag@example.com"
$offCapture = Capture ('[{"event":"sign_up","distinct_id":"dq-off-' + $tag + '","properties":{"qa_contact_off":"' + $offEmail + '"}}]')
Check "a new event is accepted while the check is off" ($offCapture.Status -eq 202)
Start-Sleep -Seconds 15
$afterOff = Send $owner GET "/data-quality/sensitive" $null $np
Check "no finding is created for the new value while the check is off" (@($afterOff.Json.findings | Where-Object { $_.property -eq "qa_contact_off" }).Count -eq 0)

Write-Host "`n8) Cleanup"
$deleted = Send $owner DELETE "/project" (@{ confirm = $projectName } | ConvertTo-Json -Compress) $np
Check "the test project is deleted -> 202" ($deleted.Status -eq 202)

if ($script:failed -eq 0) { Write-Host "`nPASSED: all data quality checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
