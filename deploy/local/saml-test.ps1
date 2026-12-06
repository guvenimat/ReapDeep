$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:3000/api/v1"
$origin = "http://localhost:3000"
$idpMetadataUrl = "http://127.0.0.1:8085/simplesaml/saml2/idp/metadata.php"
$daveEmail = "saml.dave@saml.example.com"
$davePassword = "saml-dave-test"
$erinEmail = "saml.erin@other.example.org"
$erinPassword = "saml-erin-test"
$script:failed = 0
$script:passed = 0
$script:daveId = 0
$script:previous = $null
$script:previousDomains = @()
$script:previousEnforced = $false
$script:oidcDisabled = $false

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
    $type = $null
    if ($r.Content.Headers.ContentType) { $type = $r.Content.Headers.ContentType.MediaType }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Location = $location; Text = $text; ContentType = $type }
}

function Invoke-PostForm($client, [string]$url, [string]$body, [string]$contentType = "application/x-www-form-urlencoded") {
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, $url)
    $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, $contentType)
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    $location = $null
    if ($r.Headers.Location) { $location = $r.Headers.Location.ToString() }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Location = $location; Text = $text }
}

function Encode([string]$value) { return [uri]::EscapeDataString($value) }

function Parse-Form([string]$html, [string]$baseUrl) {
    $form = [regex]::Match($html, '(?is)<form[^>]*>(.*?)</form>')
    if (-not $form.Success) { return $null }
    $tag = [regex]::Match($form.Value, '(?is)<form[^>]*>').Value
    $action = [regex]::Match($tag, '(?is)action="([^"]*)"').Groups[1].Value
    $action = [System.Net.WebUtility]::HtmlDecode($action)
    if (-not $action -or $action -eq '?') { $action = $baseUrl } else { $action = Resolve-Url $baseUrl $action }
    $fields = @{}
    $hasPassword = $false
    $hasResponse = $false
    foreach ($input in [regex]::Matches($form.Groups[1].Value, '(?is)<input\b[^>]*>')) {
        $name = [regex]::Match($input.Value, '(?is)name="([^"]*)"').Groups[1].Value
        $value = [regex]::Match($input.Value, '(?is)value="([^"]*)"').Groups[1].Value
        $type = [regex]::Match($input.Value, '(?is)type="([^"]*)"').Groups[1].Value
        if ($name) { $fields[$name] = [System.Net.WebUtility]::HtmlDecode($value) }
        if ($type -eq 'password') { $hasPassword = $true }
        if ($name -eq 'SAMLResponse') { $hasResponse = $true }
    }
    [pscustomobject]@{ Action = $action; Fields = $fields; HasPassword = $hasPassword; HasSamlResponse = $hasResponse }
}

function Form-Body([hashtable]$fields) {
    return ($fields.Keys | ForEach-Object { (Encode $_) + "=" + (Encode $fields[$_]) }) -join "&"
}

function Complete-IdpLogin($client, [string]$authorizationUrl, [string]$email, [string]$password) {
    $url = $authorizationUrl
    for ($step = 0; $step -lt 20; $step++) {
        $page = Invoke-Get $client $url
        if ($env:SAML_DEBUG) { Write-Host "DEBUG GET $url -> $($page.Status) $($page.Location)" }
        if ($page.Status -ge 300 -and $page.Status -lt 400 -and $page.Location) {
            $url = Resolve-Url $url $page.Location
            continue
        }
        if ($page.Status -ne 200) { return [pscustomobject]@{ Error = "HTTP $($page.Status)"; Form = $null } }
        $form = Parse-Form $page.Text $url
        if ($env:SAML_DEBUG) { Write-Host "DEBUG form action=$($form.Action) password=$($form.HasPassword) saml=$($form.HasSamlResponse) fields=$($form.Fields.Keys -join ',')" }
        if ($form -and $form.HasSamlResponse) {
            if ($env:SAML_DEBUG) {
                $inputs = [regex]::Matches($page.Text, '(?is)<input\b[^>]*>') | ForEach-Object {
                    $tag = $_.Value
                    $name = [regex]::Match($tag, '(?is)name="([^"]*)"').Groups[1].Value
                    $length = [regex]::Match($tag, '(?is)value="([^"]*)"').Groups[1].Value.Length
                    "$name($length)"
                }
                Write-Host "DEBUG inputs: $($inputs -join ', ')"
            }
            return [pscustomobject]@{ Error = $null; Form = $form }
        }
        if ($form -and $form.HasPassword) {
            $form.Fields["username"] = $email
            $form.Fields["password"] = $password
            $post = Invoke-PostForm $client $form.Action (Form-Body $form.Fields)
            if ($env:SAML_DEBUG) { Write-Host "DEBUG login POST -> $($post.Status) $($post.Location)" }
            if ($post.Status -ge 300 -and $post.Status -lt 400 -and $post.Location) {
                $url = Resolve-Url $form.Action $post.Location
                continue
            }
            if ($post.Status -eq 200) {
                $next = Parse-Form $post.Text $form.Action
                if ($next -and $next.HasSamlResponse) { return [pscustomobject]@{ Error = $null; Form = $next } }
                if ($next -and $next.HasPassword) { $url = $next.Action; continue }
                return [pscustomobject]@{ Error = "login POST returned no SAML form"; Form = $null }
            }
            return [pscustomobject]@{ Error = "login POST returned HTTP $($post.Status)"; Form = $null }
        }
        return [pscustomobject]@{ Error = "no login or SAML form found"; Form = $null }
    }
    return [pscustomobject]@{ Error = "too many redirects"; Form = $null }
}

function Start-Sso($client) {
    return (Send $client POST "/auth/sso/start" (Json @{ email = $daveEmail; return_to = "/#/settings" }))
}

function Submit-Acs($client, $form) {
    $body = Form-Body @{ SAMLResponse = $form.Fields["SAMLResponse"]; RelayState = $form.Fields["RelayState"] }
    return (Invoke-PostForm $client $form.Action $body)
}

$owner = New-Client
try {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $up = & docker compose --profile sso up -d saml-idp 2>&1 | Out-String
    $upCode = $LASTEXITCODE
    $ErrorActionPreference = $previous
    Check "saml-idp container starts" ($upCode -eq 0)
    Check "saml-idp metadata is ready" (WaitFor { try { (Invoke-WebRequest -UseBasicParsing $idpMetadataUrl -TimeoutSec 3).StatusCode -eq 200 } catch { $false } } 90)

    [xml]$idpMetadata = (Invoke-WebRequest -UseBasicParsing $idpMetadataUrl).Content
    $entityId = $idpMetadata.EntityDescriptor.entityID
    $descriptor = $idpMetadata.EntityDescriptor.IDPSSODescriptor
    $ssoUrl = @($descriptor.SingleSignOnService | Where-Object { $_.Binding -eq "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" })[0].Location
    $signing = @($descriptor.KeyDescriptor | Where-Object { $_.use -eq "signing" })[0]
    $certificate = ($signing.KeyInfo.X509Data.X509Certificate -replace '\s', '')
    Check "metadata has an entity id, redirect SSO URL and signing certificate" ($entityId -and $ssoUrl -and $certificate)

    Check "owner signs in" ((Login $owner $envValues.ADMIN_EMAIL $envValues.ADMIN_PASSWORD) -eq 200)
    $before = (Send $owner GET "/sso").Json
    $script:previous = $before
    $script:previousDomains = @($before.domains)
    $script:previousEnforced = [bool]$before.enforced
    $previousOidc = $before.oidc

    Write-Host "`n1) Owner configuration"
    if ($previousOidc -and $previousOidc.enabled) {
        $conflict = Send $owner PUT "/sso/saml" (Json @{
            idp_entity_id = $entityId; idp_sso_url = $ssoUrl; idp_certificate = $certificate; default_role = "viewer"; enabled = $true
        })
        Check "enabling SAML while OIDC is enabled -> 409 sso.other_protocol_enabled" ($conflict.Status -eq 409 -and $conflict.Json.code -eq "sso.other_protocol_enabled")
        $disabled = Send $owner PUT "/sso/oidc" (Json @{
            issuer = $previousOidc.issuer; client_id = $previousOidc.client_id; client_secret = $envValues.DEX_CLIENT_SECRET
            default_role = $previousOidc.default_role; enabled = $false
        })
        Check "OIDC is disabled for the SAML test" ($disabled.Status -eq 200 -and $disabled.Json.oidc.enabled -eq $false)
        $script:oidcDisabled = $true
    }
    $domains = Send $owner PUT "/sso/domains" (Json @{ domains = @("saml.example.com") })
    Check "owner saves the SAML email domain" ($domains.Status -eq 200 -and @($domains.Json.domains) -contains "saml.example.com")
    $saved = Send $owner PUT "/sso/saml" (Json @{
        idp_entity_id = $entityId; idp_sso_url = $ssoUrl; idp_certificate = $certificate; default_role = "viewer"; enabled = $true
    })
    Check "owner saves the SAML configuration" ($saved.Status -eq 200 -and $saved.Json.saml.enabled -eq $true -and $saved.Json.saml.idp_entity_id -eq $entityId)
    Check "GET /sso shows the SP identifiers" ($saved.Json.saml_service_provider.entity_id -eq "$origin/api/v1/auth/sso/saml/metadata" -and
        $saved.Json.saml_service_provider.acs_url -eq "$origin/api/v1/auth/sso/saml/acs" -and
        $saved.Json.saml_service_provider.metadata_url -eq "$origin/api/v1/auth/sso/saml/metadata")
    Check "GET /sso shows the certificate summary" ($saved.Json.saml.certificate_subject -and $saved.Json.saml.certificate_not_after)
    $oidcBeforeConflict = (Send $owner GET "/sso").Json.oidc
    $oidcConflict = Send $owner PUT "/sso/oidc" (Json @{
        issuer = "http://localhost:5556/dex"; client_id = "reapdeep-local"; client_secret = $envValues.DEX_CLIENT_SECRET
        default_role = "viewer"; enabled = $true
    })
    $oidcAfterConflict = (Send $owner GET "/sso").Json.oidc
    Check "enabling OIDC while SAML is enabled -> 409 sso.other_protocol_enabled" ($oidcConflict.Status -eq 409 -and $oidcConflict.Json.code -eq "sso.other_protocol_enabled")
    Check "the rejected OIDC PUT does not change the stored OIDC state" ((($null -eq $oidcBeforeConflict) -and ($null -eq $oidcAfterConflict)) -or
        ((Json $oidcBeforeConflict) -eq (Json $oidcAfterConflict)))

    Write-Host "`n2) SP metadata"
    $spMetadata = Invoke-Get (New-Client) "$api/auth/sso/saml/metadata"
    Check "SP metadata is served as SAML XML" ($spMetadata.Status -eq 200 -and $spMetadata.ContentType -eq "application/samlmetadata+xml")
    Check "SP metadata contains the entity id and ACS" ($spMetadata.Text -match [regex]::Escape("$origin/api/v1/auth/sso/saml/metadata") -and
        $spMetadata.Text -match [regex]::Escape("$origin/api/v1/auth/sso/saml/acs"))

    Write-Host "`n3) Full SAML login"
    $dave = New-Client
    $start = Start-Sso $dave
    Check "start returns an IdP redirect with SAMLRequest and RelayState" ($start.Status -eq 200 -and $start.Json.redirect_url -match "SAMLRequest=" -and $start.Json.redirect_url -match "RelayState=")
    $login = Complete-IdpLogin $dave $start.Json.redirect_url $daveEmail $davePassword
    if ($login.Error) { Write-Host "IdP login error: $($login.Error)" -ForegroundColor Yellow }
    Check "the IdP returns an auto-post form" ($null -eq $login.Error -and $login.Form -and $login.Form.Fields["SAMLResponse"] -and $login.Form.Fields["RelayState"])
    $acs = Submit-Acs $dave $login.Form
    Check "the ACS redirects to the completion ticket" ($acs.Status -eq 302 -and $acs.Location -match "/api/v1/auth/sso/saml/complete\?ticket=")
    $complete = Invoke-Get $dave (Resolve-Url $origin $acs.Location)
    Check "the completion sets the session and redirects" ($complete.Status -eq 302 -and $complete.Location -match "/#/settings")
    $me = (Send $dave GET "/auth/me").Json
    $ownerOrg = @((Send $owner GET "/auth/me").Json.projects | Where-Object { $_.id -eq 1 })[0].organization_id
    Check "dave is signed in as a viewer of the organization" ($me.user.email -eq $daveEmail -and @($me.projects | Where-Object { $_.role -eq "viewer" }).Count -gt 0)
    Check "dave's session only lists the organization's projects" (@($me.projects | Where-Object { $_.organization_id -ne $ownerOrg }).Count -eq 0)
    $members = @((Send $owner GET "/members").Json.members)
    $daveRow = @($members | Where-Object { $_.email -eq $daveEmail })
    Check "dave exists once in the member list" ($daveRow.Count -eq 1 -and $daveRow[0].pending -eq $false)
    $script:daveId = if ($daveRow.Count -gt 0) { $daveRow[0].user_id } else { 0 }

    Write-Host "`n4) Negative flows"
    $replay = Submit-Acs (New-Client) $login.Form
    Check "replaying the ACS POST expires -> sso_error=expired" ($replay.Status -eq 302 -and $replay.Location -match "sso_error=expired")

    $clientA = New-Client
    $startA = Start-Sso $clientA
    $loginA = Complete-IdpLogin $clientA $startA.Json.redirect_url $daveEmail $davePassword
    $acsA = Submit-Acs $clientA $loginA.Form
    $clientB = New-Client
    $noBinding = Invoke-Get $clientB (Resolve-Url $origin $acsA.Location)
    Check "completion without the binding cookie -> sso_error=invalid_state" ($noBinding.Status -eq 302 -and $noBinding.Location -match "sso_error=invalid_state")

    $tamperedClient = New-Client
    $startT = Start-Sso $tamperedClient
    $loginT = Complete-IdpLogin $tamperedClient $startT.Json.redirect_url $daveEmail $davePassword
    $xml = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($loginT.Form.Fields["SAMLResponse"]))
    $tamperedXml = $xml.Replace($daveEmail, "attacker@example.org")
    $tamperedForm = [pscustomobject]@{
        Action = $loginT.Form.Action
        Fields = @{ SAMLResponse = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($tamperedXml)); RelayState = $loginT.Form.Fields["RelayState"] }
    }
    $tampered = Submit-Acs $tamperedClient $tamperedForm
    Check "a tampered response -> sso_error=invalid_response" ($tampered.Status -eq 302 -and $tampered.Location -match "sso_error=invalid_response")

    Start-Sleep -Seconds 61
    $erin = New-Client
    $startE = Start-Sso $erin
    $loginE = Complete-IdpLogin $erin $startE.Json.redirect_url $erinEmail $erinPassword
    $acsE = Submit-Acs $erin $loginE.Form
    Check "an email outside the organization domains -> sso_error=email_not_allowed" ($acsE.Status -eq 302 -and $acsE.Location -match "sso_error=email_not_allowed")
}
catch {
    Write-Host "ERROR: $_" -ForegroundColor Red
    $script:failed++
}
finally {
    try {
        if ($script:previous) {
            $members = @((Send $owner GET "/members").Json.members)
            $daveRow = @($members | Where-Object { $_.email -eq $daveEmail })
            if ($daveRow.Count -gt 0) {
                $script:daveId = $daveRow[0].user_id
                $null = Send $owner DELETE "/members/$($script:daveId)"
            }
            $null = Send $owner DELETE "/sso/saml"
            $restoredDomains = Send $owner PUT "/sso/domains" (Json @{ domains = @($script:previousDomains) })
            if ($script:previous.oidc) {
                $oidc = $script:previous.oidc
                $restore = Send $owner PUT "/sso/oidc" (Json @{
                    issuer = $oidc.issuer; client_id = $oidc.client_id; client_secret = $envValues.DEX_CLIENT_SECRET
                    default_role = $oidc.default_role; enabled = $oidc.enabled
                })
                Check "cleanup restores the previous OIDC configuration" ($restore.Status -eq 200)
            }
            $null = Send $owner PUT "/sso/enforcement" (Json @{ enforced = $script:previousEnforced })
            $after = (Send $owner GET "/sso").Json
            Check "cleanup removes SAML and restores the domains" ($null -eq $after.saml -and (@($after.domains).Count -eq @($script:previousDomains).Count) -and
                @($after.domains | Where-Object { $script:previousDomains -notcontains $_ }).Count -eq 0)
            Check "SP identifiers are available without a SAML row" ($after.saml_service_provider.entity_id -eq "$origin/api/v1/auth/sso/saml/metadata" -and
                $after.saml_service_provider.acs_url -eq "$origin/api/v1/auth/sso/saml/acs" -and
                $after.saml_service_provider.metadata_url -eq "$origin/api/v1/auth/sso/saml/metadata")
            $afterMembers = @((Send $owner GET "/members").Json.members)
            Check "cleanup removes dave" (@($afterMembers | Where-Object { $_.email -eq $daveEmail }).Count -eq 0)
        }
    }
    catch {
        Write-Host "cleanup failed: $_" -ForegroundColor Red
        $script:failed++
    }
    if ($script:failed -eq 0) { Write-Host "`nPASSED: SAML sign-in ($script:passed checks)" -ForegroundColor Green }
    else { Write-Host "`nFAILED: $script:failed check(s)" -ForegroundColor Red; exit 1 }
}
