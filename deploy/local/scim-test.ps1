$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:3000/api/v1"
$scim = "http://localhost:3000/scim/v2"
$tag = "scim" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$email = "scim.user.$tag@scim.example.com"
$externalId = "ext-$tag"
$otherEmail = "scim.user.$tag@other.example.org"
$script:failed = 0
$script:passed = 0
$script:userId = 0
$script:tokenId = 0
$script:tokenSecret = $null
$script:revoked = $false
$script:previousDomains = @()
$script:domainsRead = $false
$script:extraUserIds = @()

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green; $script:passed++ } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

function New-Client {
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.AllowAutoRedirect = $false
    $handler.CookieContainer = New-Object System.Net.CookieContainer
    return New-Object System.Net.Http.HttpClient($handler)
}

function Json($value) { if ($null -eq $value -or $value -is [string]) { $value } else { ConvertTo-Json $value -Depth 12 -Compress } }

function Send($client, [string]$method, [string]$path, [string]$body = $null, [hashtable]$headers = @{ "X-Project-Id" = "1" }) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$api$path")
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $text; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}

function Scim-Send([string]$method, [string]$path, [string]$body = $null, [string]$token = $null) {
    $client = New-Object System.Net.Http.HttpClient
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$scim$path")
    if ($token) { $req.Headers.TryAddWithoutValidation("Authorization", "Bearer $token") | Out-Null }
    if ($body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/scim+json") }
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    $contentType = $null
    if ($r.Content.Headers.ContentType) { $contentType = $r.Content.Headers.ContentType.MediaType }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Text = $text; ContentType = $contentType; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}

function Patch-Body([string]$operationsJson) {
    '{"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":' + $operationsJson + '}'
}

$owner = New-Client
try {
    Check "owner signs in" ((Send $owner POST "/auth/login" (Json @{ email = $envValues.ADMIN_EMAIL; password = $envValues.ADMIN_PASSWORD })).Status -eq 200)
    $settings = Send $owner GET "/sso"
    if ($settings.Status -ne 200) { throw "GET /sso failed with $($settings.Status)" }
    $script:previousDomains = @($settings.Json.domains)
    $script:domainsRead = $true
    $expectedRole = if ($settings.Json.oidc) { $settings.Json.oidc.default_role } else { "viewer" }

    Write-Host "`n1) SSO settings and token"
    $domains = Send $owner PUT "/sso/domains" (Json @{ domains = @("scim.example.com") })
    Check "owner sets the SCIM test domain" ($domains.Status -eq 200 -and @($domains.Json.domains) -contains "scim.example.com")
    Check "settings expose the SCIM base URL" ($settings.Json.scim_base_url -eq "http://localhost:3000/scim/v2")
    $created = Send $owner POST "/sso/scim-tokens" (Json @{ name = "SCIM e2e $tag" })
    $script:tokenSecret = $created.Json.secret
    $script:tokenId = $created.Json.token.id
    Check "owner creates a SCIM token and the secret is returned once" ($created.Status -eq 201 -and $script:tokenSecret -match '^scim_[0-9a-f]{64}$' -and $script:tokenId -gt 0)
    $listed = Send $owner GET "/sso/scim-tokens"
    $listedRow = @($listed.Json.tokens | Where-Object { $_.id -eq $script:tokenId })
    Check "the token list shows the prefix and never the secret or hash" (
        $listed.Status -eq 200 -and $listedRow.Count -eq 1 -and $listedRow[0].prefix -eq $script:tokenSecret.Substring(0, 12) -and
        -not ($listed.Text -match [regex]::Escape($script:tokenSecret)) -and -not ($listedRow[0].PSObject.Properties.Name -contains "token_hash") -and
        -not ($listedRow[0].PSObject.Properties.Name -contains "secret"))
    $token = $script:tokenSecret

    Write-Host "`n2) Discovery"
    $config = Scim-Send GET "/ServiceProviderConfig" $null $token
    Check "ServiceProviderConfig advertises patch, filter and bearer auth" (
        $config.Status -eq 200 -and $config.ContentType -eq "application/scim+json" -and
        @($config.Json.schemas) -contains "urn:ietf:params:scim:schemas:core:2.0:ServiceProviderConfig" -and
        $config.Json.patch.supported -eq $true -and $config.Json.bulk.supported -eq $false -and
        $config.Json.filter.supported -eq $true -and $config.Json.filter.maxResults -eq 200 -and
        $config.Json.changePassword.supported -eq $false -and $config.Json.sort.supported -eq $false -and
        $config.Json.etag.supported -eq $false -and @($config.Json.authenticationSchemes)[0].type -eq "oauthbearertoken")
    $types = Scim-Send GET "/ResourceTypes" $null $token
    Check "ResourceTypes lists only User" (
        $types.Status -eq 200 -and @($types.Json.Resources).Count -eq 1 -and $types.Json.Resources[0].id -eq "User" -and
        @($types.Json.schemas) -contains "urn:ietf:params:scim:api:messages:2.0:ListResponse")
    $schemas = Scim-Send GET "/Schemas" $null $token
    Check "Schemas returns the core User schema" (
        $schemas.Status -eq 200 -and $schemas.Json.Resources[0].id -eq "urn:ietf:params:scim:schemas:core:2.0:User" -and
        @($schemas.Json.Resources[0].attributes | Where-Object { $_.name -eq "userName" -and $_.required -eq $true }).Count -eq 1)

    Write-Host "`n3) Authentication"
    $noToken = Scim-Send GET "/Users"
    Check "a missing token -> 401 SCIM error" (
        $noToken.Status -eq 401 -and @($noToken.Json.schemas) -contains "urn:ietf:params:scim:api:messages:2.0:Error" -and
        $noToken.Json.status -eq "401" -and $noToken.ContentType -eq "application/scim+json")
    $wrongToken = Scim-Send GET "/Users" $null "scim_0000000000000000000000000000000000000000000000000000000000000000"
    Check "an unknown token -> 401" ($wrongToken.Status -eq 401 -and $wrongToken.Json.status -eq "401")

    Write-Host "`n4) Create and read"
    $createBody = Json @{
        schemas = @("urn:ietf:params:scim:schemas:core:2.0:User"); userName = "SCIM.User.$tag@SCIM.example.com"; externalId = $externalId
        name = @{ givenName = "Scim"; familyName = "User $tag" }; active = $true
    }
    $createdUser = Scim-Send POST "/Users" $createBody $token
    $script:userId = [long]$createdUser.Json.id
    Check "POST creates the user active with a normalized email" (
        $createdUser.Status -eq 201 -and $createdUser.Json.active -eq $true -and $createdUser.Json.userName -eq $email -and
        $createdUser.Json.externalId -eq $externalId -and $createdUser.Json.name.formatted -eq "Scim User $tag" -and
        $createdUser.Json.displayName -eq "Scim User $tag" -and @($createdUser.Json.emails)[0].value -eq $email -and
        $createdUser.Json.meta.location -eq "http://localhost:3000/scim/v2/Users/$($script:userId)")
    $members = @((Send $owner GET "/members").Json.members)
    $member = @($members | Where-Object { $_.email -eq $email })
    Check "the user appears in /members with $expectedRole and all projects" (
        $member.Count -eq 1 -and $member[0].role -eq $expectedRole -and $member[0].all_projects -eq $true -and $member[0].pending -eq $false)
    $get = Scim-Send GET "/Users/$($script:userId)" $null $token
    Check "GET by id returns the user" ($get.Status -eq 200 -and $get.Json.id -eq "$($script:userId)" -and $get.Json.active -eq $true)

    Write-Host "`n5) Filters and pagination"
    $nameFilter = [uri]::EscapeDataString('userName eq "' + $email.ToUpperInvariant() + '"')
    $byName = Scim-Send GET "/Users?filter=$nameFilter&startIndex=1&count=100" $null $token
    Check "userName filter is case-insensitive and finds one" ($byName.Status -eq 200 -and $byName.Json.totalResults -eq 1 -and @($byName.Json.Resources).Count -eq 1)
    $externalFilter = [uri]::EscapeDataString('externalId eq "' + $externalId + '"')
    $byExternal = Scim-Send GET "/Users?filter=$externalFilter" $null $token
    Check "externalId filter finds one" ($byExternal.Status -eq 200 -and $byExternal.Json.totalResults -eq 1 -and @($byExternal.Json.Resources)[0].id -eq "$($script:userId)")
    $badFilter = Scim-Send GET "/Users?filter=$([uri]::EscapeDataString('displayName eq "x"'))" $null $token
    Check "an unsupported filter -> 400 invalidFilter" ($badFilter.Status -eq 400 -and $badFilter.Json.scimType -eq "invalidFilter")
    $unknownFilter = [uri]::EscapeDataString('userName eq "nobody.' + $tag + '@scim.example.com"')
    $unknown = Scim-Send GET "/Users?filter=$unknownFilter" $null $token
    Check "an unknown email -> 200 with totalResults 0" ($unknown.Status -eq 200 -and $unknown.Json.totalResults -eq 0 -and @($unknown.Json.Resources).Count -eq 0)
    $zero = Scim-Send GET "/Users?startIndex=0&count=0" $null $token
    Check "count=0 returns no resources and a clamped startIndex" ($zero.Status -eq 200 -and @($zero.Json.Resources).Count -eq 0 -and $zero.Json.startIndex -eq 1 -and $zero.Json.totalResults -ge 1)

    Write-Host "`n6) Duplicate and domain rules"
    $duplicate = Scim-Send POST "/Users" (Json @{ userName = $email; externalId = "ext-dup-$tag" }) $token
    Check "a duplicate POST -> 409 uniqueness" ($duplicate.Status -eq 409 -and $duplicate.Json.scimType -eq "uniqueness")
    $outside = Scim-Send POST "/Users" (Json @{ userName = $otherEmail; externalId = "ext-out-$tag" }) $token
    Check "a domain outside the SSO list -> 400 invalidValue" ($outside.Status -eq 400 -and $outside.Json.scimType -eq "invalidValue")

    Write-Host "`n7) Deactivate and reactivate"
    $deactivate = Scim-Send PATCH "/Users/$($script:userId)" (Patch-Body '[{"op":"Replace","path":"active","value":"False"}]') $token
    Check "Entra-style PATCH deactivates -> 200 active false" ($deactivate.Status -eq 200 -and $deactivate.Json.active -eq $false)
    $members = @((Send $owner GET "/members").Json.members)
    Check "the deactivated user is gone from /members" (@($members | Where-Object { $_.email -eq $email }).Count -eq 0)
    $inactive = Scim-Send GET "/Users/$($script:userId)" $null $token
    Check "GET still returns the inactive user" ($inactive.Status -eq 200 -and $inactive.Json.active -eq $false)
    $reactivate = Scim-Send PATCH "/Users/$($script:userId)" (Patch-Body '[{"op":"replace","value":{"active":true}}]') $token
    Check "standard PATCH reactivates -> 200 active true" ($reactivate.Status -eq 200 -and $reactivate.Json.active -eq $true)
    $members = @((Send $owner GET "/members").Json.members)
    $member = @($members | Where-Object { $_.email -eq $email })
    Check "the reactivated user is a member again with the same role" ($member.Count -eq 1 -and $member[0].role -eq $expectedRole)

    Write-Host "`n8) Replace"
    $replaceBody = Json @{
        schemas = @("urn:ietf:params:scim:schemas:core:2.0:User"); userName = $email; externalId = $externalId
        displayName = "SCIM Updated $tag"; active = $true
    }
    $replace = Scim-Send PUT "/Users/$($script:userId)" $replaceBody $token
    Check "PUT updates the display name" ($replace.Status -eq 200 -and $replace.Json.displayName -eq "SCIM Updated $tag")
    $replaceEmail = Scim-Send PUT "/Users/$($script:userId)" (Json @{ userName = "changed.$tag@scim.example.com"; active = $true }) $token
    Check "PUT with a different userName -> 400 mutability" ($replaceEmail.Status -eq 400 -and $replaceEmail.Json.scimType -eq "mutability")

    Write-Host "`n9) Protected users"
    $adminFilter = [uri]::EscapeDataString('userName eq "' + $envValues.ADMIN_EMAIL + '"')
    $admin = Scim-Send GET "/Users?filter=$adminFilter" $null $token
    $adminId = @($admin.Json.Resources)[0].id
    Check "the owner is listed by the userName filter" ($admin.Status -eq 200 -and $admin.Json.totalResults -eq 1 -and $adminId)
    $protect = Scim-Send PATCH "/Users/$adminId" (Patch-Body '[{"op":"replace","path":"active","value":false}]') $token
    Check "PATCH on the owner -> 403 protected" ($protect.Status -eq 403 -and $protect.Json.status -eq "403" -and $protect.Json.detail -eq "Owners and admins are managed in the dashboard")

    Write-Host "`n10) Delete"
    $delete = Scim-Send DELETE "/Users/$($script:userId)" $null $token
    Check "DELETE -> 204" ($delete.Status -eq 204)
    $gone = Scim-Send GET "/Users/$($script:userId)" $null $token
    Check "GET after DELETE -> 404" ($gone.Status -eq 404 -and $gone.Json.status -eq "404")
    $members = @((Send $owner GET "/members").Json.members)
    Check "the deleted user is not in /members" (@($members | Where-Object { $_.email -eq $email }).Count -eq 0)
    $script:userId = 0

    Write-Host "`n11) Tenant isolation"
    $isoEmail = "scim.iso.$tag@scim.example.com"
    $isoPassword = "temp-$tag"
    $iso = Send $owner POST "/members" (Json @{ email = $isoEmail; name = "SCIM ISO $tag"; password = $isoPassword; role = "viewer" })
    $isoId = [long]$iso.Json.user_id
    Check "a password member is added through /members" ($iso.Status -eq 201 -and $isoId -gt 0)
    Check "the owner removes the member through /members -> 204" ((Send $owner DELETE "/members/$isoId").Status -eq 204)
    Check "SCIM GET for the removed user -> 404" ((Scim-Send GET "/Users/$isoId" $null $token).Status -eq 404)
    Check "SCIM PATCH for the removed user -> 404" ((Scim-Send PATCH "/Users/$isoId" (Patch-Body '[{"op":"replace","path":"active","value":false}]') $token).Status -eq 404)
    Check "SCIM DELETE for the removed user -> 404" ((Scim-Send DELETE "/Users/$isoId" $null $token).Status -eq 404)
    $isoFilter = [uri]::EscapeDataString('userName eq "' + $isoEmail + '"')
    $isoList = Scim-Send GET "/Users?filter=$isoFilter" $null $token
    Check "the removed user is not visible to the filter" ($isoList.Status -eq 200 -and $isoList.Json.totalResults -eq 0)
    $isoClient = New-Client
    if ((Send $isoClient POST "/auth/login" (Json @{ email = $isoEmail; password = $isoPassword })).Status -eq 200) {
        $null = Send $isoClient POST "/auth/account/delete" (Json @{ password = $isoPassword; confirm_email = $isoEmail })
    }

    Write-Host "`n12) Protected admin"
    $adminEmail = "scim.admin.$tag@scim.example.com"
    $adminPassword = "temp-$tag"
    $admin = Send $owner POST "/members" (Json @{ email = $adminEmail; name = "SCIM Admin $tag"; password = $adminPassword; role = "admin" })
    $adminId = [long]$admin.Json.user_id
    Check "an admin member is added through /members" ($admin.Status -eq 201 -and $admin.Json.role -eq "admin" -and $adminId -gt 0)
    Check "SCIM PATCH on the admin -> 403" ((Scim-Send PATCH "/Users/$adminId" (Patch-Body '[{"op":"replace","path":"active","value":false}]') $token).Status -eq 403)
    $adminPut = Scim-Send PUT "/Users/$adminId" (Json @{ userName = $adminEmail; displayName = "Changed $tag"; active = $true }) $token
    Check "SCIM PUT on the admin -> 403" ($adminPut.Status -eq 403 -and $adminPut.Json.detail -eq "Owners and admins are managed in the dashboard")
    Check "SCIM DELETE on the admin -> 403" ((Scim-Send DELETE "/Users/$adminId" $null $token).Status -eq 403)
    Check "the admin is cleaned up through /members" ((Send $owner DELETE "/members/$adminId").Status -eq 204)

    Write-Host "`n13) Dashboard project access survives deactivate and reactivate"
    $dashEmail = "scim.dash.$tag@scim.example.com"
    $dash = Scim-Send POST "/Users" (Json @{ userName = $dashEmail; externalId = "dash-$tag"; active = $true }) $token
    $dashId = [long]$dash.Json.id
    Check "SCIM creates the dashboard test user" ($dash.Status -eq 201 -and $dashId -gt 0)
    $restricted = Send $owner PATCH "/members/$dashId" (Json @{ all_projects = $false; project_ids = @(1) })
    Check "the owner restricts the user to project 1" ($restricted.Status -eq 200 -and $restricted.Json.all_projects -eq $false -and @($restricted.Json.project_ids) -contains 1)
    Check "SCIM deactivates the restricted user" ((Scim-Send PATCH "/Users/$dashId" (Patch-Body '[{"op":"replace","path":"active","value":false}]') $token).Json.active -eq $false)
    $members = @((Send $owner GET "/members").Json.members)
    Check "the deactivated user is gone from /members" (@($members | Where-Object { $_.email -eq $dashEmail }).Count -eq 0)
    Check "SCIM reactivates the restricted user" ((Scim-Send PATCH "/Users/$dashId" (Patch-Body '[{"op":"replace","path":"active","value":true}]') $token).Json.active -eq $true)
    $members = @((Send $owner GET "/members").Json.members)
    $dashRow = @($members | Where-Object { $_.email -eq $dashEmail })
    Check "the user is a member again with project 1 only" ($dashRow.Count -eq 1 -and $dashRow[0].all_projects -eq $false -and @($dashRow[0].project_ids) -contains 1)
    Check "dashboard removal -> 204" ((Send $owner DELETE "/members/$dashId").Status -eq 204)
    Check "SCIM GET after dashboard removal -> 404" ((Scim-Send GET "/Users/$dashId" $null $token).Status -eq 404)
    $dashFilter = [uri]::EscapeDataString('userName eq "' + $dashEmail + '"')
    Check "the removed user is not visible to the filter" ((Scim-Send GET "/Users?filter=$dashFilter" $null $token).Json.totalResults -eq 0)
    $dashAgain = Scim-Send POST "/Users" (Json @{ userName = $dashEmail; externalId = "dash2-$tag"; active = $true }) $token
    $script:userId = [long]$dashAgain.Json.id
    Check "the same email can be provisioned again -> 201" ($dashAgain.Status -eq 201 -and $script:userId -gt 0)

    Write-Host "`n14) Dashboard re-add after SCIM deactivation"
    $readdEmail = "scim.readd.$tag@scim.example.com"
    $readd = Scim-Send POST "/Users" (Json @{ userName = $readdEmail; externalId = "readd-$tag"; active = $true }) $token
    $readdId = [long]$readd.Json.id
    Check "SCIM creates the re-add test user" ($readd.Status -eq 201 -and $readdId -gt 0)
    Check "SCIM deactivates the re-add test user" ((Scim-Send PATCH "/Users/$readdId" (Patch-Body '[{"op":"replace","path":"active","value":false}]') $token).Json.active -eq $false)
    $readdMember = Send $owner POST "/members" (Json @{ email = $readdEmail; name = "Re-added $tag"; role = "viewer" })
    Check "the owner re-adds the deactivated user through /members" ($readdMember.Status -eq 201)
    Check "SCIM shows the re-added user active" ((Scim-Send GET "/Users/$readdId" $null $token).Json.active -eq $true)
    Check "SCIM deactivation removes the re-added membership" ((Scim-Send PATCH "/Users/$readdId" (Patch-Body '[{"op":"replace","path":"active","value":false}]') $token).Status -eq 200)
    $members = @((Send $owner GET "/members").Json.members)
    Check "the re-added user is gone from /members again" (@($members | Where-Object { $_.email -eq $readdEmail }).Count -eq 0)
    $script:extraUserIds += $readdId

    Write-Host "`n15) Concurrent toggle"
    $concEmail = "scim.conc.$tag@scim.example.com"
    $conc = Scim-Send POST "/Users" (Json @{ userName = $concEmail; externalId = "conc-$tag"; active = $true }) $token
    $concId = [long]$conc.Json.id
    Check "SCIM creates the concurrent test user" ($conc.Status -eq 201 -and $concId -gt 0)
    $falseBody = Patch-Body '[{"op":"replace","path":"active","value":false}]'
    $trueBody = Patch-Body '[{"op":"replace","path":"active","value":true}]'
    $patchMethod = New-Object System.Net.Http.HttpMethod("PATCH")
    $offClient = New-Object System.Net.Http.HttpClient
    $offRequest = New-Object System.Net.Http.HttpRequestMessage($patchMethod, "$scim/Users/$concId")
    $offRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer $token") | Out-Null
    $offRequest.Content = New-Object System.Net.Http.StringContent($falseBody, [Text.Encoding]::UTF8, "application/scim+json")
    $onClient = New-Object System.Net.Http.HttpClient
    $onRequest = New-Object System.Net.Http.HttpRequestMessage($patchMethod, "$scim/Users/$concId")
    $onRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer $token") | Out-Null
    $onRequest.Content = New-Object System.Net.Http.StringContent($trueBody, [Text.Encoding]::UTF8, "application/scim+json")
    $offTask = $offClient.SendAsync($offRequest)
    $onTask = $onClient.SendAsync($onRequest)
    $offStatus = [int]$offTask.Result.StatusCode
    $onStatus = [int]$onTask.Result.StatusCode
    Check "both parallel toggles succeed" ($offStatus -eq 200 -and $onStatus -eq 200)
    Check "the final active=true PATCH succeeds" ((Scim-Send PATCH "/Users/$concId" $trueBody $token).Json.active -eq $true)
    Check "the final state is active and a member" ((Scim-Send GET "/Users/$concId" $null $token).Json.active -eq $true -and @((Send $owner GET "/members").Json.members | Where-Object { $_.email -eq $concEmail }).Count -eq 1)
    $script:extraUserIds += $concId

    Write-Host "`n16) externalId conflict on update"
    $conflictA = Scim-Send POST "/Users" (Json @{ userName = "scim.conflict.a.$tag@scim.example.com"; externalId = "conf-a-$tag"; active = $true }) $token
    $conflictB = Scim-Send POST "/Users" (Json @{ userName = "scim.conflict.b.$tag@scim.example.com"; externalId = "conf-b-$tag"; active = $true }) $token
    $conflictAId = [long]$conflictA.Json.id
    $conflictBId = [long]$conflictB.Json.id
    Check "two SCIM users are created" ($conflictA.Status -eq 201 -and $conflictB.Status -eq 201)
    $conflictPatch = Scim-Send PATCH "/Users/$conflictBId" (Patch-Body ('[{"op":"replace","path":"externalId","value":"conf-a-' + $tag + '"}]')) $token
    Check "an externalId conflict on PATCH -> 409 uniqueness" ($conflictPatch.Status -eq 409 -and $conflictPatch.Json.scimType -eq "uniqueness")
    $script:extraUserIds += $conflictAId
    $script:extraUserIds += $conflictBId

    Write-Host "`n17) Revoke"
    Check "owner revokes the token -> 204" ((Send $owner DELETE "/sso/scim-tokens/$($script:tokenId)").Status -eq 204)
    $script:revoked = $true
    Check "the revoked token is rejected -> 401" ((Scim-Send GET "/Users" $null $token).Status -eq 401)
    Check "an unknown token id -> 404" ((Send $owner DELETE "/sso/scim-tokens/999999999").Status -eq 404)
}
catch {
    Write-Host "ERROR: $_" -ForegroundColor Red
    $script:failed++
}
finally {
    try {
        if ($script:tokenSecret -and -not $script:revoked) {
            foreach ($cleanupUserId in @($script:extraUserIds) + @($script:userId)) {
                if ($cleanupUserId -gt 0) { $null = Scim-Send DELETE "/Users/$cleanupUserId" $null $script:tokenSecret }
            }
        }
        if ($script:tokenId -gt 0 -and -not $script:revoked) {
            $null = Send $owner DELETE "/sso/scim-tokens/$($script:tokenId)"
        }
        if ($script:domainsRead) {
            $restored = Send $owner PUT "/sso/domains" (Json @{ domains = @($script:previousDomains) })
            Check "cleanup restores the previous SSO domains" ($restored.Status -eq 200 -and (@($restored.Json.domains) -join ",") -eq (@($script:previousDomains) -join ","))
        }
    }
    catch {
        Write-Host "cleanup failed: $_" -ForegroundColor Red
        $script:failed++
    }
    if ($script:failed -eq 0) { Write-Host "`nPASSED: SCIM provisioning ($script:passed checks)" -ForegroundColor Green }
    else { Write-Host "`nFAILED: $script:failed check(s)" -ForegroundColor Red; exit 1 }
}
