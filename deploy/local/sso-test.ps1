$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:3000/api/v1"
$dexDiscovery = "http://127.0.0.1:5556/dex/.well-known/openid-configuration"
$tag = "sso" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$editorEmail = "sso-editor-$tag@example.com"
$editorPassword = "temp-$tag"
$aliceEmail = "sso.alice@sso.example.com"
$alicePassword = "sso-alice-test"
$bobEmail = "sso.bob@other.example.org"
$bobPassword = "sso-bob-test"
$carolEmail = "sso.carol@sso.example.com"
$carolPassword = "sso-carol-test"
$script:failed = 0
$script:passed = 0
$script:aliceId = 0
$script:editorId = 0
$script:carolId = 0
$script:fixtureOrgId = 0
$script:fixtureProjectId = 0

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green; $script:passed++ } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

function New-Client {
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.AllowAutoRedirect = $false
    $handler.CookieContainer = New-Object System.Net.CookieContainer
    return New-Object System.Net.Http.HttpClient($handler)
}

function Send($client, [string]$method, [string]$path, [string]$body = $null, [hashtable]$headers = @{ "X-Project-Id" = "1" }) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$api$path")
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $text; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}

function Json($value) { if ($null -eq $value -or $value -is [string]) { $value } else { ConvertTo-Json $value -Depth 12 -Compress } }

function Login($client, [string]$email, [string]$password) {
    return (Send $client POST "/auth/login" ('{"email":"' + $email + '","password":"' + $password + '"}')).Status
}

function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep 2 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}

function Pg([string]$sql) {
    (docker compose exec -T postgres psql -U reapdeep -d reapdeep -q -tAc $sql | Out-String).Trim()
}

function Resolve-Url([string]$base, [string]$location) {
    if ($location -match '^[a-zA-Z][a-zA-Z0-9+.-]*://') { return $location }
    return [System.Uri]::new([System.Uri]$base, $location).AbsoluteUri
}

function Invoke-Get($client, [string]$url) {
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Get, $url)
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    $location = $null
    if ($r.Headers.Location) { $location = $r.Headers.Location.ToString() }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Location = $location; Text = $text }
}

function Invoke-PostForm($client, [string]$url, [string]$body) {
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, $url)
    $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/x-www-form-urlencoded")
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    $location = $null
    if ($r.Headers.Location) { $location = $r.Headers.Location.ToString() }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Location = $location; Text = $text }
}

function Form-Action([string]$text) {
    $match = [regex]::Match($text, '<form[^>]*action="([^"]+)"')
    if (-not $match.Success) { return $null }
    return $match.Groups[1].Value.Replace('&amp;', '&')
}

function Complete-IdpLogin($client, [string]$authorizationUrl, [string]$email, [string]$password, [bool]$stopBeforeCallback = $false) {
    $url = $authorizationUrl
    for ($step = 0; $step -lt 16; $step++) {
        $page = Invoke-Get $client $url
        if ($page.Status -ge 300 -and $page.Status -lt 400 -and $page.Location) {
            $next = Resolve-Url $url $page.Location
            if ($next -match '/api/v1/auth/sso/oidc/callback') {
                if ($stopBeforeCallback) { return [pscustomobject]@{ Response = $null; CallbackUrl = $next } }
                return [pscustomobject]@{ Response = (Invoke-Get $client $next); CallbackUrl = $next }
            }
            $url = $next
            continue
        }
        if ($page.Status -ne 200) { return [pscustomobject]@{ Response = $page; CallbackUrl = $null } }
        $action = Form-Action $page.Text
        if ($action -and $page.Text -match 'name="password"') {
            $post = Invoke-PostForm $client (Resolve-Url $url $action) ("login=" + [uri]::EscapeDataString($email) + "&password=" + [uri]::EscapeDataString($password))
            if ($post.Status -ge 300 -and $post.Status -lt 400 -and $post.Location) {
                $url = Resolve-Url (Resolve-Url $url $action) $post.Location
                continue
            }
            return [pscustomobject]@{ Response = $post; CallbackUrl = $null }
        }
        if ($page.Text -match 'name="approval"') {
            $target = if ($action) { Resolve-Url $url $action } else { $url }
            $req = [regex]::Match($page.Text, 'name="req" value="([^"]+)"')
            $form = if ($req.Success) { "req=" + [uri]::EscapeDataString($req.Groups[1].Value) + "&approval=approve" } else { "approval=approve" }
            $post = Invoke-PostForm $client $target $form
            if ($post.Status -ge 300 -and $post.Status -lt 400 -and $post.Location) {
                $url = Resolve-Url $target $post.Location
                continue
            }
            return [pscustomobject]@{ Response = $post; CallbackUrl = $null }
        }
        return [pscustomobject]@{ Response = $page; CallbackUrl = $null }
    }
    return [pscustomobject]@{ Response = $null; CallbackUrl = $null }
}

function Start-Sso($client, [string]$email) {
    return (Send $client POST "/auth/sso/start" (Json @{ email = $email; return_to = "/#/settings" }))
}

$owner = New-Client
$started = $false
try {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $up = & docker compose --profile sso up -d dex 2>&1 | Out-String
    $upCode = $LASTEXITCODE
    $ErrorActionPreference = $previous
    $started = $upCode -eq 0
    Check "dex container starts" $started
    Check "dex discovery is ready" (WaitFor { try { (Invoke-WebRequest -UseBasicParsing $dexDiscovery -TimeoutSec 3).StatusCode -eq 200 } catch { $false } } 90)

    Check "owner signs in" ((Login $owner $envValues.ADMIN_EMAIL $envValues.ADMIN_PASSWORD) -eq 200)
    $null = Send $owner DELETE "/sso/oidc"
    $null = Send $owner PUT "/sso/enforcement" '{"enforced":false}'
    $null = Send $owner PUT "/sso/domains" '{"domains":[]}'
    $ownerId = [long](Pg "SELECT id FROM users WHERE email = '$($envValues.ADMIN_EMAIL)'")
    foreach ($fixtureRow in @((Pg "SELECT o.id || '|' || COALESCE((SELECT p.id FROM projects p WHERE p.organization_id = o.id ORDER BY p.id LIMIT 1)::text, '') FROM organizations o WHERE o.name LIKE 'SSO scope org %'") -split "`r?`n")) {
        if (-not $fixtureRow) { continue }
        $parts = $fixtureRow.Split('|')
        $leftoverOrgId = [long]$parts[0]
        if ($parts.Count -lt 2 -or -not $parts[1]) { continue }
        $leftoverProjectId = [long]$parts[1]
        $null = Pg "INSERT INTO organization_members (organization_id, user_id, role, all_projects) VALUES ($leftoverOrgId, $ownerId, 'owner', true) ON CONFLICT DO NOTHING"
        foreach ($leftover in @((Send $owner GET "/members" -headers @{ "X-Project-Id" = "$leftoverProjectId" }).Json.members | Where-Object { $_.user_id -ne $ownerId })) {
            $null = Send $owner DELETE "/members/$($leftover.user_id)" -headers @{ "X-Project-Id" = "$leftoverProjectId" }
        }
    }
    foreach ($leftover in @((Send $owner GET "/members").Json.members | Where-Object { $_.email -eq $aliceEmail -or $_.email -eq $carolEmail })) {
        $null = Send $owner DELETE "/members/$($leftover.user_id)"
    }

    Write-Host "`n1) OIDC configuration"
    $secret = $envValues.DEX_CLIENT_SECRET
    $config = Send $owner PUT "/sso/oidc" (Json @{
        issuer = "http://localhost:5556/dex"; client_id = "reapdeep-local"; client_secret = $secret; default_role = "viewer"; enabled = $true
    })
    Check "owner saves the OIDC configuration" ($config.Status -eq 200 -and $config.Json.oidc.enabled -eq $true)
    $domains = Send $owner PUT "/sso/domains" (Json @{ domains = @("sso.example.com") })
    Check "owner saves the SSO domain" ($domains.Status -eq 200 -and @($domains.Json.domains) -contains "sso.example.com")
    $settings = Send $owner GET "/sso"
    Check "settings show a stored secret and the callback URL" ($settings.Json.oidc.has_client_secret -eq $true -and $settings.Json.oidc.callback_url -eq "http://localhost:3000/api/v1/auth/sso/oidc/callback")
    Check "the client secret is never returned" (-not ($settings.Text -match [regex]::Escape($secret)) -and -not ($settings.Text -match "client_secret_encrypted"))

    Write-Host "`n2) Sign-in"
    Check "an unknown email domain is not configured -> 404" ((Start-Sso (New-Client) "nobody@unknown.example.net").Status -eq 404)
    $alice = New-Client
    $start = Start-Sso $alice $aliceEmail
    Check "start returns an authorization URL with PKCE" ($start.Status -eq 200 -and $start.Json.redirect_url -match "code_challenge_method=S256" -and $start.Json.redirect_url -match "response_type=code")
    $first = Complete-IdpLogin $alice $start.Json.redirect_url $aliceEmail $alicePassword
    Check "the callback redirects to the dashboard" ($first.Response.Status -eq 302 -and $first.Response.Location -match "/#/settings")
    $me = (Send $alice GET "/auth/me").Json
    Check "alice is signed in as a viewer of the organization" ($me.user.email -eq $aliceEmail -and @($me.projects | Where-Object { $_.id -eq 1 -and $_.role -eq "viewer" }).Count -eq 1)

    $script:fixtureOrgId = [long](Pg "INSERT INTO organizations (name) VALUES ('SSO scope org $tag') RETURNING id")
    $script:fixtureProjectId = [long](Pg "INSERT INTO projects (organization_id, name, public_key, timezone) VALUES ($script:fixtureOrgId, 'SSO scope project $tag', 'pk_sso_$tag', 'Europe/Istanbul') RETURNING id")
    $null = Pg "INSERT INTO organization_members (organization_id, user_id, role, all_projects) VALUES ($script:fixtureOrgId, $($me.user.id), 'viewer', true)"
    $null = Pg "INSERT INTO organization_members (organization_id, user_id, role, all_projects) VALUES ($script:fixtureOrgId, $ownerId, 'owner', true) ON CONFLICT DO NOTHING"

    $alice2 = New-Client
    $start2 = Start-Sso $alice2 $aliceEmail
    $second = Complete-IdpLogin $alice2 $start2.Json.redirect_url $aliceEmail $alicePassword
    Check "a second SSO login succeeds" ($second.Response.Status -eq 302 -and $second.Response.Location -match "/#/settings")
    $scoped = (Send $alice2 GET "/auth/me").Json
    Check "an SSO session only lists its own organization's projects" (@($scoped.projects | Where-Object { $_.organization_id -eq $script:fixtureOrgId }).Count -eq 0 -and @($scoped.projects | Where-Object { $_.id -eq 1 }).Count -eq 1)
    Check "an SSO session cannot use another organization's project" ((Send $alice2 GET "/metadata" -headers @{ "X-Project-Id" = "$script:fixtureProjectId" }).Status -in 403, 404)
    $passwordChange = Send $alice2 POST "/auth/password" '{"current_password":"x","new_password":"12345678"}'
    Check "an SSO session cannot change the account password" ($passwordChange.Status -eq 403 -and $passwordChange.Json.code -eq "auth.sso_session_not_allowed")
    $accountDelete = Send $alice2 POST "/auth/account/delete" (Json @{ password = "x"; confirm_email = $aliceEmail })
    Check "an SSO session cannot delete the account" ($accountDelete.Status -eq 403 -and $accountDelete.Json.code -eq "auth.sso_session_not_allowed")
    $members = @((Send $owner GET "/members").Json.members)
    $aliceRow = @($members | Where-Object { $_.email -eq $aliceEmail })
    $script:aliceId = if ($aliceRow.Count -gt 0) { $aliceRow[0].user_id } else { 0 }
    Check "alice exists once in the member list and is active" ($aliceRow.Count -eq 1 -and $aliceRow[0].pending -eq $false)

    Write-Host "`n3) Negative flows"
    $replay = Invoke-Get $alice $first.CallbackUrl
    Check "replaying the callback expires -> sso_error=expired" ($replay.Status -eq 302 -and $replay.Location -match "sso_error=expired")

    $clientA = New-Client
    $startA = Start-Sso $clientA $aliceEmail
    $pending = Complete-IdpLogin $clientA $startA.Json.redirect_url $aliceEmail $alicePassword $true
    $clientB = New-Client
    $noBinding = Invoke-Get $clientB $pending.CallbackUrl
    Check "a callback without the binding cookie -> sso_error=invalid_state" ($noBinding.Status -eq 302 -and $noBinding.Location -match "sso_error=invalid_state")

    Start-Sleep -Seconds 61
    $bob = New-Client
    $startBob = Start-Sso $bob $aliceEmail
    $notAllowed = Complete-IdpLogin $bob $startBob.Json.redirect_url $bobEmail $bobPassword
    Check "an email outside the organization domains -> sso_error=email_not_allowed" ($notAllowed.Response.Status -eq 302 -and $notAllowed.Response.Location -match "sso_error=email_not_allowed")

    Write-Host "`n3b) Existing users and removal"
    $carol = Send $owner POST "/members" (Json @{ email = $carolEmail; name = "SSO Carol $tag"; password = $carolPassword; role = "viewer" })
    $script:carolId = $carol.Json.user_id
    Check "carol is added with a password" ($carol.Status -eq 201 -and $script:carolId -gt 0)
    $carolClient = New-Client
    $carolStart = Start-Sso $carolClient $carolEmail
    $carolLogin = Complete-IdpLogin $carolClient $carolStart.Json.redirect_url $carolEmail $carolPassword
    Check "an existing member links with SSO" ($carolLogin.Response.Status -eq 302 -and $carolLogin.Response.Location -match "/#/settings")
    Check "owner removes carol -> 204" ((Send $owner DELETE "/members/$script:carolId").Status -eq 204)
    $carolRemoved = New-Client
    $carolStart2 = Start-Sso $carolRemoved $carolEmail
    $carolDenied = Complete-IdpLogin $carolRemoved $carolStart2.Json.redirect_url $carolEmail $carolPassword
    Check "SSO does not re-add an existing user after removal -> sso_error=not_a_member" ($carolDenied.Response.Status -eq 302 -and $carolDenied.Response.Location -match "sso_error=not_a_member")

    Write-Host "`n4) Enforcement"
    $editor = Send $owner POST "/members" (Json @{ email = $editorEmail; name = "SSO Editor $tag"; password = $editorPassword; role = "editor" })
    $script:editorId = $editor.Json.user_id
    Check "password editor is created" ($editor.Status -eq 201 -and $script:editorId -gt 0)
    $editorClient = New-Client
    Check "editor signs in with a password" ((Login $editorClient $editorEmail $editorPassword) -eq 200)
    $enforce = Send $owner PUT "/sso/enforcement" '{"enforced":true}'
    Check "owner turns enforcement on" ($enforce.Status -eq 200 -and $enforce.Json.enforced -eq $true)
    Check "the editor's password session ends -> 401" ((Send $editorClient GET "/auth/me").Status -eq 401)
    $blocked = Send (New-Client) POST "/auth/login" (Json @{ email = $editorEmail; password = $editorPassword })
    Check "the editor's correct password is refused -> 403 auth.sso_required" ($blocked.Status -eq 403 -and $blocked.Json.code -eq "auth.sso_required")
    Check "a wrong password still gets 401" ((Login (New-Client) $editorEmail "wrong-$tag") -eq 401)
    Check "the owner keeps password sign-in" ((Login (New-Client) $envValues.ADMIN_EMAIL $envValues.ADMIN_PASSWORD) -eq 200)
    Check "alice's SSO session keeps working" ((Send $alice GET "/auth/me").Status -eq 200)
    Check "owner turns enforcement off" ((Send $owner PUT "/sso/enforcement" '{"enforced":false}').Json.enforced -eq $false)
}
catch {
    Write-Host "ERROR: $_" -ForegroundColor Red
    $script:failed++
}
finally {
    try {
        if ($script:editorId -gt 0) { $null = Send $owner DELETE "/members/$($script:editorId)" }
        if ($script:aliceId -gt 0 -and $script:fixtureProjectId -gt 0) { $null = Send $owner DELETE "/members/$($script:aliceId)" -headers @{ "X-Project-Id" = "$script:fixtureProjectId" } }
        if ($script:aliceId -gt 0) { $null = Send $owner DELETE "/members/$($script:aliceId)" }
        if ($script:carolId -gt 0) { $null = Send $owner DELETE "/members/$($script:carolId)" }
        $null = Send $owner PUT "/sso/enforcement" '{"enforced":false}'
        $carolClean = New-Client
        if ((Login $carolClean $carolEmail $carolPassword) -eq 200) {
            $null = Send $carolClean POST "/auth/account/delete" (Json @{ password = $carolPassword; confirm_email = $carolEmail })
        }
        $null = Send $owner DELETE "/sso/oidc"
        $null = Send $owner PUT "/sso/domains" '{"domains":[]}'
        $after = (Send $owner GET "/sso").Json
        Check "cleanup leaves the organization without SSO" ($null -eq $after.oidc -and @($after.domains).Count -eq 0 -and $after.enforced -eq $false)
    }
    catch {
        Write-Host "cleanup failed: $_" -ForegroundColor Red
        $script:failed++
    }
    if ($script:failed -eq 0) { Write-Host "`nPASSED: SSO sign-in ($script:passed checks)" -ForegroundColor Green }
    else { Write-Host "`nFAILED: $script:failed check(s)" -ForegroundColor Red; exit 1 }
}
