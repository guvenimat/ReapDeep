$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$dash = "http://localhost:3000"
$tag = "gt" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$name = "Group test $tag"
$script:failed = 0
$http = New-Object System.Net.Http.HttpClient

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

function New-Client {
    $h = New-Object System.Net.Http.HttpClientHandler
    $h.CookieContainer = New-Object System.Net.CookieContainer
    New-Object System.Net.Http.HttpClient($h)
}

function Send($client, [string]$method, [string]$path, [string]$body = $null, [hashtable]$headers = @{ "X-Project-Id" = "1" }) {
    for ($attempt = 1; ; $attempt++) {
        $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$dash$path")
        foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
        if ($body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
        $r = $client.SendAsync($req).Result
        $text = $r.Content.ReadAsStringAsync().Result
        if ([int]$r.StatusCode -ne 429 -or $attempt -ge 2) { break }
        $wait = if ($r.Headers.RetryAfter -and $r.Headers.RetryAfter.Delta) { [int][Math]::Ceiling($r.Headers.RetryAfter.Delta.TotalSeconds) } else { 60 }
        Write-Host "  (request quota reached, waiting $wait s)" -ForegroundColor DarkGray
        Start-Sleep -Seconds $wait
    }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }); Raw = $text }
}

function WaitFor($desc, [scriptblock]$cond, $seconds = 60) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $cond) { return $true }
        Start-Sleep -Seconds 2
    }
    Write-Host "  TIMEOUT: $desc" -ForegroundColor Red
    $script:failed++
    return $false
}

$owner = New-Client
$login = Send $owner POST "/api/v1/auth/login" (('{"email":"' + $envValues.ADMIN_EMAIL + '","password":"' + $envValues.ADMIN_PASSWORD + '"}'))
if ($login.Status -ne 200) { throw "owner login failed (rate limited? wait a minute)" }

$created = Send $owner POST "/api/v1/projects" (('{"name":"' + $name + '","timezone":"Europe/Istanbul"}'))
if ($created.Status -ne 201) { throw "project creation failed: $($created.Status) $($created.Raw)" }
$projectId = $created.Json.id
$publicKey = $created.Json.public_key
$headers = @{ "X-Project-Id" = "$projectId" }
$captureUrl = "http://localhost:8000/capture"
$script:captureHttp = New-Object System.Net.Http.HttpClient
Start-Sleep -Seconds 35

function Capture($events) {
    $body = @{ api_key = $publicKey; batch = $events } | ConvertTo-Json -Depth 12 -Compress
    $r = $script:captureHttp.PostAsync($captureUrl, (New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "text/plain"))).Result
    if ([int]$r.StatusCode -ne 202) { throw "capture HTTP $([int]$r.StatusCode)" }
}

function Ev($eventName, $distinctId, $groups, $extra = @{}) {
    $props = @{ '$groups' = $groups }
    foreach ($k in $extra.Keys) { $props[$k] = $extra[$k] }
    @{ event = $eventName; distinct_id = $distinctId; properties = $props }
}

function GroupIdentify($company, $plan, $industry, $employees) {
    @{
        event = '$groupidentify'; distinct_id = "company-admin-$company"
        properties = @{
            '$group_type' = 'company'; '$group_key' = $company
            '$group_set' = @{ plan = $plan; industry = $industry; employees = $employees }
        }
    }
}

$companies = @('example-co-01', 'example-co-02', 'example-co-03')
$plans = @{ 'example-co-01' = 'pro'; 'example-co-02' = 'pro'; 'example-co-03' = 'free' }
$industries = @{ 'example-co-01' = 'software'; 'example-co-02' = 'retail'; 'example-co-03' = 'media' }
$people = @{
    'example-co-01' = @("group-a1-$tag", "group-a2-$tag")
    'example-co-02' = @("group-b1-$tag")
    'example-co-03' = @("group-c1-$tag")
}

Write-Host "`n1) Test project and group data"
Capture @(
    (Ev 'view' $people['example-co-01'][0] @{ company = 'example-co-01' }),
    (Ev 'view' $people['example-co-01'][1] @{ company = 'example-co-01' }),
    (Ev 'buy' $people['example-co-01'][0] @{ company = 'example-co-01' }),
    (Ev 'view' $people['example-co-02'][0] @{ company = 'example-co-02' }),
    (Ev 'buy' $people['example-co-02'][0] @{ company = 'example-co-02' }),
    (Ev 'view' $people['example-co-03'][0] @{ company = 'example-co-03' })
)
foreach ($company in $companies) {
    Capture @((GroupIdentify $company $plans[$company] $industries[$company] (100 + $company.Length)))
}
Check "test project created" ($projectId -gt 0 -and $publicKey -match '^pk_')

$types = WaitFor "group type registration" {
    $r = Send $owner GET "/api/v1/group-types" -headers $headers
    $r.Status -eq 200 -and @($r.Json.group_types | Where-Object { $_.name -eq 'company' }).Count -eq 1
}
Check "company group type is registered" $types

$list = WaitFor "three groups" {
    $r = Send $owner GET "/api/v1/groups?type=company&limit=50" -headers $headers
    $r.Status -eq 200 -and @($r.Json.groups).Count -eq 3
}
$groupList = (Send $owner GET "/api/v1/groups?type=company&limit=50" -headers $headers).Json.groups
Check "three groups are listed" ($list -and @($groupList).Count -eq 3)

$search = (Send $owner GET "/api/v1/groups?type=company&search=example-co-02" -headers $headers).Json.groups
Check "group key search finds one group" (@($search).Count -eq 1 -and $search[0].group_key -eq 'example-co-02')
$propertySearch = (Send $owner GET "/api/v1/groups?type=company&search=software" -headers $headers).Json.groups
Check "property value search finds the software company" (@($propertySearch).Count -eq 1 -and $propertySearch[0].group_key -eq 'example-co-01')
$meta = (Send $owner GET "/api/v1/metadata" -headers $headers).Json
$metaCompany = @($meta.group_types | Where-Object { $_.name -eq 'company' })[0]
Check "metadata exposes group properties for suggestions" ($metaCompany -and (@($metaCompany.properties) -contains 'plan') -and (@($metaCompany.properties) -contains 'industry'))

$detailReady = WaitFor "group detail is populated" {
    $d = Send $owner GET "/api/v1/groups/detail?type=company&key=example-co-01" -headers $headers
    $d.Status -eq 200 -and $d.Json.properties.plan -eq 'pro' -and $d.Json.member_count -eq 2 -and @($d.Json.events).Count -ge 3
}
$detail = (Send $owner GET "/api/v1/groups/detail?type=company&key=example-co-01" -headers $headers)
Check "group detail has properties and two members" ($detailReady -and $detail.Status -eq 200 -and $detail.Json.properties.plan -eq 'pro' -and $detail.Json.member_count -eq 2)
Check "group detail lists recent events" (@($detail.Json.events).Count -ge 3)

Write-Host "`n2) Group analytics"
$uniqueBody = '{"series":[{"event":"view","metric":"unique_groups","group_type":"company"}],"interval":"day","filters":[],"deduplicate":false}'
$unique = WaitFor "unique groups trend" {
    $r = Send $owner POST "/api/v1/query/trends" $uniqueBody -headers $headers
    $r.Status -eq 200 -and $r.Json.results[0].total -eq 3
}
Check "unique_groups counts three companies" $unique

$proFilter = '{"series":[{"event":"view","metric":"unique_groups","group_type":"company"}],"interval":"day","filters":[{"scope":"group","group_type":"company","property":"plan","op":"eq","value":"pro"}],"deduplicate":false}'
$pro = (Send $owner POST "/api/v1/query/trends" $proFilter -headers $headers).Json.results[0]
Check "group property filter counts two pro companies" ($pro.total -eq 2)

$breakdown = '{"series":[{"event":"view","metric":"total"}],"interval":"day","filters":[],"breakdown":{"scope":"group","group_type":"company","property":"plan","limit":5},"deduplicate":false}'
$bd = (Send $owner POST "/api/v1/query/trends" $breakdown -headers $headers).Json.results
$proEvents = @($bd | Where-Object { $_.breakdown_value -eq 'pro' })[0]
$freeEvents = @($bd | Where-Object { $_.breakdown_value -eq 'free' })[0]
Check "group property breakdown: pro has 3 views, free has 1" ($proEvents.total -eq 3 -and $freeEvents.total -eq 1)

$funnelBody = '{"steps":[{"event":"view"},{"event":"buy"}],"window_seconds":86400,"filters":[],"sampling":1,"aggregation_group_type":"company"}'
$funnel = WaitFor "group funnel" {
    $r = Send $owner POST "/api/v1/query/funnels" $funnelBody -headers $headers
    $r.Status -eq 200 -and $r.Json.results[0].steps[0].count -eq 3 -and $r.Json.results[0].steps[1].count -eq 2
}
Check "group funnel counts three groups at view and two at buy" $funnel
$drill = Send $owner POST "/api/v1/query/funnels/persons" '{"steps":[{"event":"view"},{"event":"buy"}],"aggregation_group_type":"company"}' -headers $headers
Check "group funnel person drill-down is rejected" ($drill.Status -eq 400)

Write-Host "`n3) Delete, invalid entries and the type limit"
$deleted = Send $owner DELETE "/api/v1/groups?type=company&key=example-co-03" -headers $headers
Check "manager deletes a group -> 204" ($deleted.Status -eq 204)
$afterDelete = WaitFor "deleted group disappears from the list" {
    $r = Send $owner GET "/api/v1/groups?type=company&limit=50" -headers $headers
    @($r.Json.groups | Where-Object { $_.group_key -eq 'example-co-03' }).Count -eq 0
}
Check "deleted group is gone from the list" $afterDelete
$freeGone = WaitFor "deleted group no longer matches the property filter" {
    $r = Send $owner POST "/api/v1/query/trends" '{"series":[{"event":"view","metric":"unique_groups","group_type":"company"}],"interval":"day","filters":[{"scope":"group","group_type":"company","property":"plan","op":"eq","value":"free"}],"deduplicate":false}' -headers $headers
    $r.Status -eq 200 -and $r.Json.results[0].total -eq 0
}
Check "deleted group no longer matches its property filter" $freeGone

Capture @(
    (Ev "invalid_$tag" "invalid-person-$tag" @{ BadType = 'bad'; bad = 7; company = 'ok'; team = 'growth' })
)
$invalid = WaitFor "invalid event is stored" {
    $r = Send $owner GET "/api/v1/events?event=invalid_$tag&limit=10" -headers $headers
    $r.Status -eq 200 -and @($r.Json.events).Count -ge 1
}
$invalidProps = (Send $owner GET "/api/v1/events?event=invalid_$tag&limit=10" -headers $headers).Json.events[0].properties
$invalidGroups = $invalidProps.'$groups'
Check "invalid group entries are dropped, valid entries stay" ($invalid -and $invalidGroups.company -eq 'ok' -and $null -eq $invalidGroups.BadType -and $null -eq $invalidGroups.bad -and $invalidGroups.team -eq 'growth')

Capture @((Ev "limit_$tag" "limit-$tag" @{ company = 'example-co-01'; 'teama' = 'member'; 'teamb' = 'member'; 'teamc' = 'member'; 'teamd' = 'member' }))
$limited = WaitFor "five active group types" {
    $r = Send $owner GET "/api/v1/group-types" -headers $headers
    @($r.Json.group_types).Count -eq 5
}
Capture @((Ev "limit_$tag" "limit-teame-$tag" @{ company = 'example-co-01'; 'teame' = 'member' }))
Start-Sleep -Seconds 3
$typesAfter = (Send $owner GET "/api/v1/group-types" -headers $headers).Json.group_types
Check "a sixth group type is not registered" ($limited -and @($typesAfter | Where-Object { $_.name -eq 'teame' }).Count -eq 0)
Check "the five active types are listed" (@($typesAfter).Count -eq 5)

$deletedType = Send $owner DELETE "/api/v1/group-types/teama" -headers $headers
Check "manager deletes a group type -> 204" ($deletedType.Status -eq 204)
$restored = Send $owner POST "/api/v1/group-types/teama/restore" -headers $headers
Check "restoring a deleted type with room -> 204" ($restored.Status -eq 204)
$deletedSecond = Send $owner DELETE "/api/v1/group-types/teamb" -headers $headers
Check "deleting a second type frees its slot -> 204" ($deletedSecond.Status -eq 204)
Capture @((Ev "limit_$tag" "limit-teamf-$tag" @{ company = 'example-co-01'; 'teamf' = 'member' }))
$null = WaitFor "a replacement type fills the free slot" { @((Send $owner GET "/api/v1/group-types" -headers $headers).Json.group_types).Count -eq 5 }
$restoredAtLimit = Send $owner POST "/api/v1/group-types/teamb/restore" -headers $headers
Check "restoring a deleted type at the limit -> 409" ($restoredAtLimit.Status -eq 409)

$removeProject = Send $owner DELETE "/api/v1/project" (('{"confirm":"' + $name + '"}')) -headers $headers
Check "test project deleted -> 202" ($removeProject.Status -eq 202)

if ($script:failed -eq 0) { Write-Host "`nPASSED: all group analytics checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
