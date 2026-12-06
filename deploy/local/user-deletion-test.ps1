$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:3000/api/v1"
$tag = "ud" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$ownerEmail = $envValues.ADMIN_EMAIL
$ownerPassword = $envValues.ADMIN_PASSWORD
$script:failed = 0

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}
function New-Client {
    $h = New-Object System.Net.Http.HttpClientHandler
    $h.CookieContainer = New-Object System.Net.CookieContainer
    New-Object System.Net.Http.HttpClient($h)
}
function Send($client, [string]$method, [string]$path, $body = $null, [hashtable]$headers = @{ "X-Project-Id" = "1" }) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$api$path")
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($null -ne $body) {
        $json = if ($body -is [string]) { $body } else { ConvertTo-Json $body -Compress -Depth 8 }
        $req.Content = New-Object System.Net.Http.StringContent($json, [Text.Encoding]::UTF8, "application/json")
    }
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function Login($client, [string]$email, [string]$password) {
    (Send $client POST "/auth/login" @{ email = $email; password = $password }).Status
}
function Pg([string]$sql) {
    (docker compose exec -T postgres psql -U reapdeep -d reapdeep -q -tAc $sql | Out-String).Trim()
}
function WaitFor([scriptblock]$cond, [int]$seconds = 30) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep -Seconds 2 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}

$owner = New-Client
if ((Login $owner $ownerEmail $ownerPassword) -ne 200) { throw "owner login failed (rate limited? wait a minute)" }

$keeperEmail = "keeper_$tag@example.com"; $keeperPassword = "keeper-pass-$tag"
$keeper = Send $owner POST "/members" @{ email = $keeperEmail; name = "Keeper $tag"; password = $keeperPassword; role = "editor" }
$keeperId = $keeper.Json.user_id
Check "keeper added so the owner is the last owner with other members" ($keeper.Status -eq 201)

Write-Host "`n1) Last owner"
$r = Send $owner POST "/auth/account/delete" @{ password = $ownerPassword; confirm_email = $ownerEmail }
Check "the last owner with other members -> 409 account.last_owner" ($r.Status -eq 409 -and $r.Json.code -eq "account.last_owner")
Check "the owner session survives the refusal" ((Send $owner GET "/auth/me").Status -eq 200)

Write-Host "`n2) Self-deletion happy path"
$adminEmail = "delete_admin_$tag@example.com"; $adminPassword = "delete-pass-$tag"
$r = Send $owner POST "/members" @{ email = $adminEmail; name = "Delete admin $tag"; password = $adminPassword; role = "admin" }
$adminId = $r.Json.user_id
$admin = New-Client
Check "admin signs in" ($r.Status -eq 201 -and (Login $admin $adminEmail $adminPassword) -eq 200)
$insight = Send $admin POST "/insights" @{ name = "Delete insight $tag"; kind = "trends"; query = @{ series = @(@{ event = '$pageview'; metric = 'total' }); filters = @(); deduplicate = $false; chart = 'line' } }
Check "admin creates content" ($insight.Status -eq 201)
$alert = Send $admin POST "/alerts" @{ name = "Delete alert $tag"; insight_id = $insight.Json.id; condition = "above"; threshold = 0.1; window = "day"; channel = "email"; email_to = @($adminEmail, $ownerEmail) }
Check "admin creates an email alert with their own address" ($alert.Status -eq 201)
$key = Send $admin POST "/api-keys" @{ name = "Delete key $tag"; scope = "read" }
Check "admin creates an API key" ($key.Status -eq 201)
$wrongEmail = Send $admin POST "/auth/account/delete" @{ password = $adminPassword; confirm_email = "wrong_$tag@example.com" }
Check "wrong confirmation email -> 400" ($wrongEmail.Status -eq 400 -and $wrongEmail.Json.code -eq "auth.account_email_confirmation_mismatch")
$wrongPassword = Send $admin POST "/auth/account/delete" @{ password = "wrong-$tag"; confirm_email = $adminEmail }
Check "wrong password -> 403" ($wrongPassword.Status -eq 403 -and $wrongPassword.Json.code -eq "auth.account_password_incorrect")
$deleted = Send $admin POST "/auth/account/delete" @{ password = $adminPassword; confirm_email = $adminEmail }
Check "account deletion -> 200 with one remaining API key" ($deleted.Status -eq 200 -and $deleted.Json.api_keys_created -eq 1)
Check "old session -> 401" ((Send $admin GET "/auth/me").Status -eq 401)
Check "cannot sign in after deletion -> 401" ((Login (New-Client) $adminEmail $adminPassword) -eq 401)
$insights = (Send $owner GET "/insights").Json.insights
$keptInsight = @($insights | Where-Object { $_.name -eq "Delete insight $tag" })[0]
Check "content remains with a null creator" ($keptInsight -and $null -eq $keptInsight.created_by)
$alerts = (Send $owner GET "/alerts").Json.alerts
$keptAlert = @($alerts | Where-Object { $_.id -eq $alert.Json.id })[0]
Check "the deleted user's email is removed from alert recipients" ($keptAlert -and -not (@($keptAlert.email_to) -contains $adminEmail))
$keyClient = New-Client
Check "the API key the deleted user created still works" ((Send $keyClient GET "/metadata" -headers @{ Authorization = "Bearer $($key.Json.key)" }).Status -eq 200)
$null = Send $owner DELETE "/alerts/$($alert.Json.id)"
$null = Send $owner DELETE "/insights/$($insight.Json.id)"
$null = Send $owner DELETE "/api-keys/$($key.Json.api_key.id)"

Write-Host "`n3) Sole member organization"
Start-Sleep -Seconds 61
$soleEmail = "sole_member_$tag@example.com"; $solePassword = "sole-pass-$tag"
$r = Send $owner POST "/members" @{ email = $soleEmail; name = "Sole $tag"; password = $solePassword; role = "editor" }
$soleId = $r.Json.user_id
Check "sole member account created" ($r.Status -eq 201)
$orgName = "User deletion org $tag"
$orgId = [long](Pg "INSERT INTO organizations (name) VALUES ('$orgName') RETURNING id")
$publicKey = "pk_ud_$tag"
$projectId = [long](Pg "INSERT INTO projects (organization_id, name, public_key, timezone) VALUES ($orgId, 'User deletion project $tag', '$publicKey', 'Europe/Istanbul') RETURNING id")
$null = Pg "INSERT INTO organization_members (organization_id, user_id, role) VALUES ($orgId, $soleId, 'owner')"
$sole = New-Client
Check "sole member signs in" ((Login $sole $soleEmail $solePassword) -eq 200)
$capture = '{"api_key":"' + $publicKey + '","batch":[{"event":"user_deletion_fixture","distinct_id":"ud_' + $tag + '"}]}'
$ingest = New-Object System.Net.Http.HttpClient
$accepted = $false
$deadline = (Get-Date).AddSeconds(45)
while (-not $accepted -and (Get-Date) -lt $deadline) {
    $resp = $ingest.PostAsync("http://localhost:8000/capture", (New-Object System.Net.Http.StringContent($capture, [Text.Encoding]::UTF8, "application/json"))).Result
    if ([int]$resp.StatusCode -eq 202) { $accepted = $true } else { Start-Sleep -Seconds 3 }
}
Check "fixture project accepts an event" $accepted
$r = Send $sole POST "/auth/account/delete" @{ password = $solePassword; confirm_email = $soleEmail }
Check "sole member without delete_organizations -> 409" ($r.Status -eq 409 -and $r.Json.code -eq "account.sole_member_organizations" -and $r.Json.error -match [regex]::Escape($orgName))
$r = Send $sole POST "/auth/account/delete" @{ password = $solePassword; confirm_email = $soleEmail; delete_organizations = $true }
Check "sole member with delete_organizations -> 200" ($r.Status -eq 200)
Check "the disposable organization and project are gone" ((Pg "SELECT count(*) FROM organizations WHERE id = $orgId") -eq "0" -and (Pg "SELECT count(*) FROM projects WHERE id = $projectId") -eq "0")
$completed = WaitFor { (Pg "SELECT count(*) FROM project_deletions WHERE project_id = $projectId AND completed_at IS NOT NULL") -eq "1" } 150
Check "the worker completed the project deletion" $completed
$sr = (docker compose exec -T starrocks mysql "-h127.0.0.1" -P9030 -uroot -N -e "SELECT count(*) FROM analytics.events WHERE project_id = $projectId" | Out-String).Trim()
Check "the worker removed the fixture events from StarRocks" ($sr -eq "0")

Write-Host "`n4) Pending invitation removal"
$pendingEmail = "pending_$tag@example.com"
$pending = Send $owner POST "/members" @{ email = $pendingEmail; name = "Pending $tag"; role = "viewer" }
$pendingId = $pending.Json.user_id
Check "pending invite created" ($pending.Status -eq 201 -and $pending.Json.pending -eq $true)
Check "pending member removed -> 204" ((Send $owner DELETE "/members/$pendingId").Status -eq 204)
$again = Send $owner POST "/members" @{ email = $pendingEmail; name = "Pending again $tag"; role = "viewer" }
Check "re-invite creates a new user row" ($again.Status -eq 201 -and $again.Json.user_id -ne $pendingId -and $again.Json.pending -eq $true)
$null = Send $owner DELETE "/members/$($again.Json.user_id)"

Write-Host "`n5) Cleanup"
Start-Sleep -Seconds 61
$null = Send $owner DELETE "/members/$keeperId"
$keeper = New-Client
$null = Login $keeper $keeperEmail $keeperPassword
Check "keeper account cleanup -> 200" ((Send $keeper POST "/auth/account/delete" @{ password = $keeperPassword; confirm_email = $keeperEmail }).Status -eq 200)

if ($script:failed -eq 0) { Write-Host "`nPASSED: all user deletion checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
