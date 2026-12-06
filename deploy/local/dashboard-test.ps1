$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$readKey = $envValues.READ_API_KEY
$tag = "dt" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$anonA = "anonA_$tag"; $user = "user_$tag"; $anonB = "anonB_$tag"
$chrome = if ($env:OS -eq 'Windows_NT') { "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" } else { "/usr/bin/google-chrome" }
$temp = if ($env:TEMP) { $env:TEMP } else { [IO.Path]::GetTempPath() }
$ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36"
$dash = "http://localhost:3000"
$script:failed = 0
$http = New-Object System.Net.Http.HttpClient

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}
function Fill([string]$s) { $s.Replace('__TAG__', $tag).Replace('__A__', $anonA).Replace('__U__', $user).Replace('__B__', $anonB) }
function Capture([string]$batchJson) {
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, "http://localhost:8000/capture")
    $req.Headers.TryAddWithoutValidation("User-Agent", $ua) | Out-Null
    $req.Content = New-Object System.Net.Http.StringContent((Fill ('{"api_key":"pk_dev_local","batch":' + $batchJson + '}')), [Text.Encoding]::UTF8, "text/plain")
    if ([int]$http.SendAsync($req).Result.StatusCode -ne 202) { throw "capture failed" }
}
function Api([string]$path, [string]$body) {
    $req = New-Object System.Net.Http.HttpRequestMessage($(if ($body) { [System.Net.Http.HttpMethod]::Post } else { [System.Net.Http.HttpMethod]::Get }), "$dash$(Fill $path)")
    $req.Headers.TryAddWithoutValidation("Authorization", "Bearer $readKey") | Out-Null
    if ($body) { $req.Content = New-Object System.Net.Http.StringContent((Fill $body), [Text.Encoding]::UTF8, "application/json") }
    $http.SendAsync($req).Result.Content.ReadAsStringAsync().Result | ConvertFrom-Json
}

$cdpPort = 9333
$cdpProfile = Join-Path $temp "rd-dash-$tag"
Start-Process $chrome -ArgumentList @("--headless=new", "--disable-gpu", "--no-first-run", "--remote-debugging-port=$cdpPort",
    "--user-data-dir=$cdpProfile", "--window-size=1400,900", "about:blank")
$deadline = (Get-Date).AddSeconds(15)
do { Start-Sleep -Milliseconds 300; try { $browserWs = (Invoke-RestMethod "http://127.0.0.1:$cdpPort/json/version").webSocketDebuggerUrl } catch {} } until ($browserWs -or (Get-Date) -gt $deadline)
if (-not $browserWs) { throw "Chrome DevTools did not start" }

$script:cdpId = 0
function CdpCall($ws, [string]$method, $params) {
    $id = ++$script:cdpId
    $msg = @{ id = $id; method = $method; params = $params } | ConvertTo-Json -Depth 5 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($msg)
    $ws.SendAsync((New-Object 'ArraySegment[byte]' -ArgumentList @(, $bytes)), 'Text', $true, [Threading.CancellationToken]::None).Wait()
    $buf = New-Object byte[] 1048576
    while ($true) {
        $ms = New-Object IO.MemoryStream
        do {
            $r = $ws.ReceiveAsync((New-Object 'ArraySegment[byte]' -ArgumentList @(, $buf)), [Threading.CancellationToken]::None).Result
            $ms.Write($buf, 0, $r.Count)
        } until ($r.EndOfMessage)
        $resp = [Text.Encoding]::UTF8.GetString($ms.ToArray()) | ConvertFrom-Json
        if ($resp.id -eq $id) { return $resp }
    }
}

function Dom([string]$hash, [string]$readyJs) {
    $target = Invoke-RestMethod -Method Put "http://127.0.0.1:$cdpPort/json/new?$([uri]::EscapeDataString("$dash/$hash"))"
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    $ws.ConnectAsync([uri]$target.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()
    try {
        $cond = "document.readyState === 'complete' && !!($readyJs) && !document.querySelector('.stale')"
        $deadline = (Get-Date).AddSeconds(20)
        do {
            Start-Sleep -Milliseconds 250
            $ok = (CdpCall $ws "Runtime.evaluate" @{ expression = "Boolean($cond)"; returnByValue = $true }).result.result.value
        } until ($ok -or (Get-Date) -gt $deadline)
        if (-not $ok) { Write-Host "  (timeout: $hash)" -ForegroundColor Yellow }
        return (CdpCall $ws "Runtime.evaluate" @{ expression = "document.documentElement.outerHTML"; returnByValue = $true }).result.result.value
    }
    finally {
        $ws.Dispose()
        Invoke-RestMethod "http://127.0.0.1:$cdpPort/json/close/$($target.id)" | Out-Null
    }
}
$hasTable = { param($id) "document.querySelector('[data-testid=`"$id`"] tbody tr')" }
function Q([string]$json) { [uri]::EscapeDataString((Fill $json)) }
function Section([string]$html, [string]$id) {
    $i = $html.IndexOf("data-testid=""$id""")
    if ($i -lt 0) { return "" }
    $j = $html.IndexOf("data-testid=", $i + 20)
    if ($j -lt 0) { $j = $html.Length }
    $html.Substring($i, $j - $i)
}

Write-Host "`n0) Sign-in"
$html = Dom "" "document.querySelector('[data-testid=login-form]')"
Check "login screen is shown without a session" ($html -match 'data-testid="login-form"' -and $html -notmatch 'data-testid="trends-chart"')
$html = Dom "" "(function(){const l=document.querySelector('[data-testid=forgot-link]');if(l&&!window.__fg){window.__fg=1;l.click()}return false})() || document.querySelector('[data-testid=forgot-form]')"
Check "'Forgot your password?' opens the reset request form" ((Section $html "forgot-form") -match 'Send reset link')
$badToken = "x" * 43
$html = Dom "#/reset?token=$badToken" "document.querySelector('[data-testid=set-password-invalid] .error')"
Check "a reset link with an unknown token shows that it cannot be used" ((Section $html "set-password-form") -match 'cannot be used' -and $html -match 'invalid, already used or expired')
$fill = "(function(){const f=document.querySelector('[data-testid=login-form]');if(!f)return true;const set=(n,v)=>{const i=f.querySelector('input[name='+n+']');Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(i,v);i.dispatchEvent(new Event('input',{bubbles:true}))};if(!window.__step){set('email','$($envValues.ADMIN_EMAIL)');set('password','$($envValues.ADMIN_PASSWORD)');window.__step=1;return false}if(window.__step===1){window.__step=2;f.requestSubmit()}return false})() && document.querySelector('[data-testid=user-email]')"
$html = Dom "" $fill
Check "signing in through the form shows the workspace with the user's email" ((Section $html "user-email") -match [regex]::Escape($envValues.ADMIN_EMAIL))

Write-Host "`n1) Test data (tag: $tag)"
Capture '[{"event":"page___TAG__","distinct_id":"__A__"},{"event":"page___TAG__","distinct_id":"__A__"},{"event":"step1___TAG__","distinct_id":"__A__","properties":{"$current_url":"https://example.com/products/1"}}]'
Start-Sleep -Milliseconds 300
Capture '[{"event":"$identify","distinct_id":"__U__","properties":{"$anon_distinct_id":"__A__","$set":{"email":"__U__@example.com","plan":"pro"}}}]'
Start-Sleep -Milliseconds 300
Capture '[{"event":"page___TAG__","distinct_id":"__U__"},{"event":"step2___TAG__","distinct_id":"__U__"},{"event":"step3___TAG__","distinct_id":"__U__","properties":{"amount":499}}]'
Capture '[{"event":"step1___TAG__","distinct_id":"__B__"}]'
Capture '[{"event":"$pageview","distinct_id":"web___TAG__","properties":{"$pathname":"/dt-__TAG__","$session_id":"s___TAG__","$device_type":"Desktop","$browser":"Chrome","$os":"Windows"}}]'
Capture '[{"event":"recommendation_shown","distinct_id":"__B__","properties":{"model":"co_viewed","placement":"pdp-__TAG__","item_ids":["a","b"]}},{"event":"recommendation_shown","distinct_id":"__B__","properties":{"model":"co_viewed","placement":"pdp-__TAG__","item_ids":["a","c"]}},{"event":"recommendation_clicked","distinct_id":"__B__","properties":{"model":"co_viewed","placement":"pdp-__TAG__","item_id":"a","position":1}}]'

Write-Host "  Waiting for StarRocks ingestion and identity sync..."
$deadline = (Get-Date).AddSeconds(60)
do {
    Start-Sleep 2
    $t = Api "/api/v1/query/trends" '{"series":[{"event":"page___TAG__","metric":"unique_users"},{"event":"step3___TAG__"},{"event":"step1___TAG__","metric":"unique_users"}]}'
    $p = Api "/api/v1/persons?search=__U__&identified=true"
    $ready = $t.results[0].total -eq 1 -and $t.results[1].total -eq 1 -and $t.results[2].total -eq 2 -and @($p.persons).Count -eq 1
} until ($ready -or (Get-Date) -gt $deadline)
Check "data ready" $ready
$personId = $p.persons[0].id

Write-Host "`n2) Connection status and nginx proxy"
Check "/healthz through nginx" ((Invoke-WebRequest "$dash/healthz" -UseBasicParsing).Content -match '"postgres":"ok".*"starrocks":"ok"')
$html = Dom "#/events" "document.querySelector('.status.ok')"
Check "top bar shows 'Connected'" ((Section $html "connection-status") -match "Connected")
$html = Dom "#/dashboards" "(function(){const b=document.querySelector('.bell-button');if(b&&!window.__bell){window.__bell=1;b.click();return false}return false})() || (document.querySelector('[data-testid=notification-preferences]') ?? false)"
Check "the notification bell opens the preferences control" ($html -match 'data-testid="notification-preferences"')
$html = Dom "#/dashboards" "(function(){const bell=document.querySelector('.bell-button');if(bell&&!window.__bell){window.__bell=1;bell.click();return false}const b=document.querySelector('[data-testid=notification-preferences]');if(b&&!window.__np){window.__np=1;b.click();return false}return false})() || (document.querySelector('[data-testid=notification-preferences-list]') ?? false)"
Check "notification preferences list the kinds" ($html -match 'Stopped experiment results' -and $html -match 'data-kind="alert_fired"')

Write-Host "`n3) Trends tab"
$q = Q '{"series":[{"event":"page___TAG__","metric":"total"},{"event":"page___TAG__","metric":"unique_users"}],"filters":[],"deduplicate":false,"chart":"line"}'
$html = Dom "#/trends?range=24h&q=$q" (& $hasTable "trends-table")
$chart = Section $html "trends-chart"; $table = Section $html "trends-table"
Check "SVG line chart rendered (2 series)" (([regex]::Matches($chart, 'class="line"')).Count -eq 2)
Check "legend with 2 series" (([regex]::Matches($chart, '<li>')).Count -eq 2)
Check "table: total events = 3 (2 anonymous + 1 after identify)" ($table -match 'Total events</td><td class="num strong">3</td>')
Check "table: unique users = 1 (anonymous + identified merged)" ($table -match 'Unique users</td><td class="num strong">1</td>')
$q = Q '{"series":[{"event":"page___TAG__","metric":"total"}],"filters":[],"deduplicate":false,"chart":"bar"}'
$chart = Section (Dom "#/trends?range=24h&q=$q" "document.querySelector('[data-testid=trends-chart] path[fill]')") "trends-chart"
Check "bar chart mode (rounded column path)" ($chart -match '<path fill="var\(--series-1\)" d="M[\d.]+,[\d.]+V[\d.]+Q')
$q = Q '{"series":[{"event":"page___TAG__","metric":"total"},{"event":"page___TAG__","metric":"unique_users"}],"filters":[],"deduplicate":false,"chart":"line","formula":"A / B","compare":true}'
$html = Dom "#/trends?range=24h&q=$q" "document.querySelector('[data-testid=trends-table] tbody tr') && document.querySelector('[data-testid=trend-total-0]')"
Check "formula A / B: one tile with events per user = 3" ((Section $html "trend-total-0") -match '>3</div>' -and -not ($html -match 'data-testid="trend-total-1"'))
Check "compare: formula line plus a dashed previous-period line" (([regex]::Matches((Section $html "trends-chart"), 'class="line dashed"')).Count -eq 1 -and ([regex]::Matches((Section $html "trends-chart"), 'class="line"')).Count -eq 1)
Check "table keeps the series and the formula rows" ((Section $html "trends-table") -match 'Formula: A / B' -and (Section $html "trends-table") -match 'Unique users')

Write-Host "`n4) Funnels tab"
$q = Q '{"steps":["step1___TAG__","step2___TAG__","step3___TAG__"],"window_seconds":604800,"filters":[]}'
$html = Dom "#/funnels?range=7d&q=$q" (& $hasTable "funnel-table")
$chart = Section $html "funnel-chart"; $table = Section $html "funnel-table"
Check "SVG funnel bars (all 3 steps filled: 2, 1, 1)" (([regex]::Matches($chart, '<path fill="var\(--series-1\)"')).Count -eq 3)
$counts = [regex]::Matches($table, '<td class="num strong">(\d+)</td>') | ForEach-Object { $_.Groups[1].Value }
Check "table: persons per step 2/1/1 -> $($counts -join '/')" (($counts -join '/') -eq "2/1/1")
Check "table: step 3 conversion 50%" ($table -match '>50%<')
$html = Dom "#/funnels?range=7d&q=$q" "(function(){const b=document.querySelector('button.dropoff[data-step=`"1`"]');if(b&&!window.__d){window.__d=1;b.click()}return false})() || document.querySelector('[data-testid=funnel-dropped] tbody tr')"
$panel = Section $html "funnel-dropped"
Check "clicking the step 2 drop-off lists the 1 person who left (anonymous B)" ($panel -match '1 persons reached step 1' -and $html -match 'cell-sub">anonymous' -and $html -match 'data-testid="save-dropped-cohort"')
Check "the funnel has a property correlation picker" ($html -match 'data-testid="property-correlation-picker"')

Write-Host "`n4b) RFM and Lifecycle tabs"
$q = Q '{"window_days":365,"purchase_event":"step3___TAG__","amount_property":"amount","filters":[]}'
$html = Dom "#/rfm?q=$q" "document.querySelector('[data-testid=rfm-grid] td') && document.querySelector('[data-testid=rfm-segments] tbody tr')"
Check "RFM: one customer (anonymous + identified merged)" ((Section $html "rfm-customers") -match '>1</div>')
Check "RFM: 5x5 grid of cells" (([regex]::Matches((Section $html "rfm-grid"), '<td class="heat ')).Count -eq 25)
Check "RFM: the only customer is scored R1 F1 (Lost)" ((Section $html "rfm-grid") -match 'R1 · F1 · Lost: 1 customers')
Check "RFM: segment table lists all 11 segments with a cohort action" (([regex]::Matches($html, 'data-testid="cohort-[a-z_]+"')).Count -eq 11)
$q = Q '{"event":"page___TAG__","period":"day","lookback_days":90,"filters":[]}'
$html = Dom "#/lifecycle?range=7d&q=$q" "document.querySelector('[data-testid=lifecycle-chart] svg path[fill]') && document.querySelector('[data-testid=lifecycle-table] tbody tr')"
Check "Lifecycle: one new person today" ((Section $html "lifecycle-new") -match '>1</div>')
Check "Lifecycle: one stacked bar for the new person" (([regex]::Matches((Section $html "lifecycle-chart"), '<path fill="var\(--series-1\)"')).Count -eq 1)
Check "Lifecycle: table's latest period has new = 1, active = 1" ((Section $html "lifecycle-table") -match '<tbody><tr><td class="nowrap">[^<]+</td><td class="num">1</td><td class="num">0</td><td class="num">0</td><td class="num neg">0</td><td class="num strong">1</td>')

Write-Host "`n4b2) Web analytics tab"
$q = Q '{"filters":[{"property":"$pathname","op":"eq","value":"/dt-__TAG__"}],"pages":"top","sources":"referring_domain","devices":"device_type"}'
$html = Dom "#/web?range=24h&q=$q" "document.querySelector('[data-testid=web-pages] tbody tr') && document.querySelector('[data-testid=web-chart] svg')"
Check "Web analytics: one visitor, one pageview, one session, all bounced" ((Section $html "web-visitors") -match '>1</div>' -and (Section $html "web-pageviews") -match '>1</div>' -and (Section $html "web-sessions") -match '>1</div>' -and (Section $html "web-bounce-rate") -match '>100%</div>')
Check "Web analytics: visitors and pageviews chart with two lines" (([regex]::Matches((Section $html "web-chart"), 'class="line"')).Count -eq 2)
Check "Web analytics: the page, the direct source and the desktop device are listed" ((Section $html "web-pages") -match "data-value=""/dt-$tag""" -and (Section $html "web-sources") -match '>Direct<' -and (Section $html "web-devices") -match 'data-value="Desktop"')
Check "Web analytics offers save, CSV and chart notes" ($html -match 'data-testid="save-insight"' -and $html -match 'data-testid="export-csv"' -and $html -match 'data-annotations=""')

$html = Dom "#/stickiness?range=24h" "document.querySelector('[data-testid=save-insight]')"
Check "Stickiness tab offers save and an event-or-action field" ($html -match 'data-testid="save-insight"' -and $html -match 'placeholder="event or action"')

$html = Dom "#/cohorts/new" "document.querySelector('[data-testid=cohort-editor]')"
Check "the cohort editor accepts an event or action" ($html -match 'placeholder="event or action"')

$html = Dom "#/alerts" "document.querySelector('[data-testid=alerts-card]') && !document.querySelector('.skeleton')"
Check "Alerts tab renders for the owner with a 'New alert' action" ($html -match 'data-testid="alerts-card"' -and $html -match 'data-testid="new-alert"')
$html = Dom "#/alerts" "(function(){const b=document.querySelector('[data-testid=new-alert]');if(b&&!window.__na){window.__na=1;b.click()}return false})() || document.querySelector('[data-testid=alert-send-test]')"
Check "the alert editor offers 'Send test'" ($html -match 'data-testid="alert-editor"' -and $html -match '>Create alert<' -and $html -match 'data-testid="alert-send-test"[^>]*>Send test<')
Check "the alert editor offers extra root cause dimensions" ($html -match 'Root cause dimensions' -and $html -match 'Add dimension')
$html = Dom "#/flags" "document.querySelector('[data-testid=flags-card]') && !document.querySelector('.skeleton')"
Check "Feature flags tab renders for the owner with a 'New flag' action" ($html -match 'data-testid="flags-card"' -and $html -match 'data-testid="new-flag"')
$html = Dom "#/flags" "(function(){const b=document.querySelector('[data-testid=new-flag]');if(b&&!window.__f){window.__f=1;b.click();return false}const a=document.querySelector('[data-testid=flag-editor] .add-button');if(a&&window.__f===1){window.__f=2;a.click()}return false})() || document.querySelector('[data-testid=flag-editor] .suggest input')"
Check "the flag editor opens with a person property field that suggests names" ((Section $html "flag-editor") -match 'role="combobox"' -and (Section $html "flag-editor") -match 'Create flag')
$ownerHandler = New-Object System.Net.Http.HttpClientHandler
$ownerHandler.CookieContainer = New-Object System.Net.CookieContainer
$ownerHttp = New-Object System.Net.Http.HttpClient($ownerHandler)
function Owner([string]$method, [string]$path, $body = $null) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$dash/api/v1$path")
    $req.Headers.TryAddWithoutValidation("X-Project-Id", "1") | Out-Null
    if ($null -ne $body) { $req.Content = New-Object System.Net.Http.StringContent((ConvertTo-Json $body -Depth 6 -Compress), [Text.Encoding]::UTF8, "application/json") }
    $r = $ownerHttp.SendAsync($req).Result
    $t = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($t) { try { $t | ConvertFrom-Json } catch { $null } } else { $null }) }
}
$null = Owner POST "/auth/login" @{ email = $envValues.ADMIN_EMAIL; password = $envValues.ADMIN_PASSWORD }
$lockFlag = (Owner POST "/flags" @{ key = "lock-$tag"; name = "Lock check $tag"; enabled = $true; rollout_percentage = 100; variants = @(@{ key = "control"; percentage = 50 }, @{ key = "test"; percentage = 50 }) }).Json
$lockExperiment = (Owner POST "/experiments" @{ name = "Lock experiment $tag"; flag_id = $lockFlag.id; metric = @{ kind = "conversion"; event = "step3_$tag" } }).Json
$started = (Owner POST "/experiments/$($lockExperiment.id)/start").Status
$html = Dom "#/flags" "(function(){const b=document.querySelector('button[aria-label=`"Edit lock-$tag`"]');if(b&&!window.__l){window.__l=1;b.click()}return false})() || document.querySelector('[data-testid=flag-locked]')"
$lockedInputs = ([regex]::Matches($html, '<input[^>]*aria-label="Variant (key|percentage)"[^>]*disabled=""')).Count
Check "a flag used by a running experiment shows 'Locked by experiment' in its editor ($started)" ($started -eq 200 -and (Section $html "flag-locked") -match "Locked by experiment Lock experiment $tag")
Check "its variant keys and percentages are disabled, rollout stays editable ($lockedInputs of 4 disabled)" ($lockedInputs -eq 4 -and $html -notmatch '<input[^>]*aria-label="Rollout percentage"[^>]*disabled=""')
Check "the flags table marks the locked flag" ($html -match "flag-lock[^>]*>Locked by Lock experiment $tag<")
$null = Owner POST "/experiments/$($lockExperiment.id)/stop"
$cleaned = (Owner DELETE "/experiments/$($lockExperiment.id)").Status -eq 204 -and (Owner DELETE "/flags/$($lockFlag.id)").Status -eq 204
Check "the lock check's experiment and flag are deleted" $cleaned
$html = Dom "#/dashboards" "(function(){const b=document.querySelector('.bell-button');if(b&&!window.__b1){window.__b1=1;b.click();return false}const p=document.querySelector('[data-testid=notification-preferences]');if(p&&!window.__p1){window.__p1=1;p.click();return false}const c=document.querySelector('input[data-kind=alert_fired]');if(c&&!window.__c1){window.__c1=1;c.click();return false}const c2=document.querySelector('input[data-kind=alert_fired]');if(c2&&!c2.checked){document.body.setAttribute('data-muted','1');return true}return false})()"
$prefs = @((Owner GET "/notifications/preferences").Json.preferences)
Check "unchecking a kind mutes it" ($html -match 'data-muted="1"' -and @($prefs | Where-Object { $_.kind -eq "alert_fired" -and -not $_.enabled }).Count -eq 1)
$html = Dom "#/dashboards" "(function(){const b=document.querySelector('.bell-button');if(b&&!window.__b2){window.__b2=1;b.click();return false}const p=document.querySelector('[data-testid=notification-preferences]');if(p&&!window.__p2){window.__p2=1;p.click();return false}const c=document.querySelector('input[data-kind=alert_fired]');if(c&&!window.__c2){window.__c2=1;c.click();return false}const c2=document.querySelector('input[data-kind=alert_fired]');if(c2&&c2.checked){document.body.setAttribute('data-enabled','1');return true}return false})()"
$prefs = @((Owner GET "/notifications/preferences").Json.preferences)
Check "checking it again unmutes" ($html -match 'data-enabled="1"' -and @($prefs | Where-Object { $_.kind -eq "alert_fired" -and $_.enabled }).Count -eq 1)
$guardCohort = (Owner POST "/cohorts" @{ name = "UI guard $tag"; kind = "static"; members = @("guard-$tag") }).Json
$guardFlag = (Owner POST "/flags" @{ key = "ui-guard-$tag"; name = "UI guard $tag"; enabled = $false; rollout_percentage = 100; variants = @(); conditions = @(@{ property = '$cohort'; op = 'in_cohort'; value = $guardCohort.id }) }).Json
$html = Dom "#/cohorts/$($guardCohort.id)" "document.querySelector('[data-testid=cohort-detail]') && document.querySelector('.dashboard-bar button.danger') && !document.querySelector('.skeleton')"
$html = Dom "#/cohorts/$($guardCohort.id)" "(function(){const b=document.querySelector('.dashboard-bar button.danger');if(b&&!window.__gd){window.__gd=1;b.click();return false}return document.querySelector('.form-message.error')?.textContent || false})()"
Check "deleting a cohort used by a flag shows the guard message" ($html -match 'used by the feature flag' -and $html -match "ui-guard-$tag")
Check "the guarded cohort is kept" ((Owner GET "/cohorts/$($guardCohort.id)").Status -eq 200)
Check "the guard check's flag and cohort are deleted" ((Owner DELETE "/flags/$($guardFlag.id)").Status -eq 204 -and (Owner DELETE "/cohorts/$($guardCohort.id)").Status -eq 204)
$html = Dom "#/experiments" "document.querySelector('[data-testid=experiments-card]') && !document.querySelector('.skeleton')"
Check "Experiments tab renders for the owner with a 'New experiment' action" ($html -match 'data-testid="experiments-card"' -and $html -match 'data-testid="new-experiment"')
$html = Dom "#/experiments/new" "document.querySelector('[data-testid=experiment-editor] .suggest input') && !document.querySelector('.skeleton')"
Check "the experiment editor opens with a goal event field that suggests names and a flag picker" ((Section $html "experiment-editor") -match 'role="combobox"' -and (Section $html "experiment-editor") -match 'id="experiment-flag"' -and (Section $html "experiment-editor") -match 'Create experiment')
Check "the experiment editor has a secondary metrics section" ($html -match 'Secondary metrics' -and $html -match 'data-testid="add-secondary-metric"')
$html = Dom "#/experiments" "document.querySelector('[data-testid=sample-size]') && document.querySelector('[data-testid=calculate-sample-size]')"
Check "the experiments page has a sample size calculator" ($html -match 'data-testid="sample-size"' -and $html -match 'data-testid="calculate-sample-size"')
$html = Dom "#/experiments" "(function(){const b=document.querySelector('[data-testid=calculate-sample-size]');if(b&&!window.__ss){window.__ss=1;b.click()}return false})() || (document.querySelector('[data-testid=sample-size-result]')?.textContent.includes('3,841') ?? false)"
Check "the sample size calculator shows 3,841 per variant and 7,682 total" ($html -match '3,841' -and $html -match '7,682')

Write-Host "`n4c) Catalog tab"
$html = Dom "#/catalog" "[...document.querySelectorAll('[data-testid=recommendation-performance] tbody tr')].some((r) => r.textContent.includes('pdp-$tag'))"
$perf = Section $html "recommendation-performance"
Check "Live performance: this run's placement has 2 impressions, 1 click, 50% click rate" ($perf -match "<td>co_viewed</td><td>pdp-$tag</td><td class=""num"">2</td><td class=""num"">1</td><td class=""num"">50%</td><td class=""num"">0</td><td class=""num"">0%</td>")

Write-Host "`n5) Events tab"
$q = Q '{"event":"","distinct_id":"","person_id":"","limit":50}'
$table = Section (Dom "#/events?range=7d&q=$q" (& $hasTable "events-table")) "events-table"
Check "table contains this run's events (anonymous and identified)" ($table -match "anonA_$tag" -and $table -match "user_$tag" -and $table -match "step3_$tag")
Check "person column links to the Persons tab" ($table -match ('href="#/persons/' + $personId + '"'))
Check "page and browser columns filled" ($table -match '/products/1' -and $table -match 'Chrome / Windows')

Write-Host "`n6) Persons tab"
$html = Dom "#/persons" (& $hasTable "persons-table")
Check "person list (identified) contains this user" ((Section $html "persons-table") -match "$user@example.com")
$html = Dom "#/persons/$personId" "document.querySelector('[data-testid=person-distinct-ids] li') && document.querySelector('[data-testid=person-detail] [data-testid=events-table] tbody tr')"
$ids = Section $html "person-distinct-ids"
Check "person detail: anonymous + identified distinct_ids" ($ids -match $anonA -and $ids -match $user)
Check "person detail: properties (plan: pro)" ($ids -match '<pre class="json">[^<]*"plan": "pro"')
Check "person detail: owner sees 'Delete person data'" ((Section $html "request-deletion") -match 'Delete person data')
$rfmHtml = Dom "#/persons/$personId" "document.querySelector('[data-testid=person-rfm]') && !/Loading/.test(document.querySelector('[data-testid=person-rfm]').textContent)"
Check "person detail: customer value card (no purchase event -> no segment)" ((Section $rfmHtml "person-rfm") -match 'No purchases in this window')
$cohortsHtml = Dom "#/persons/$personId" "document.querySelector('[data-testid=person-cohorts]') && !/Loading/.test(document.querySelector('[data-testid=person-cohorts]').textContent)"
Check "person detail: cohorts card loads" ((Section $cohortsHtml "person-cohorts") -match 'Not in any cohort|cohort-chip')
$evTable = Section $html "events-table"
$rows = ([regex]::Matches($evTable, '<tr class="clickable')).Count
Check "person event history: anonymous + after identify = 7 events -> $rows" ($rows -eq 7)

Write-Host "`n6b) Groups tab"
$html = Dom "#/groups" "document.querySelector('main') && (document.querySelector('[data-testid=groups-table]') || document.querySelector('.empty-title')) && !document.querySelector('.stale')"
Check "Groups tab renders a list or an empty state" ($html -match 'groups-table' -or $html -match 'No groups match')

Write-Host "`n7) Settings"
$html = Dom "#/settings" "document.querySelector('[data-testid=members-table] tbody tr') && document.querySelector('[data-testid=api-keys-table] tbody tr')"
Check "members table lists the owner" ((Section $html "members-table") -match [regex]::Escape($envValues.ADMIN_EMAIL) -and (Section $html "members-table") -match 'owner')
Check "role selector offers editor and viewer" ((Section $html "members-table") -match '>editor<' -and (Section $html "members-table") -match '>viewer<')
Check "delete account card is shown" ($html -match 'data-testid="delete-account"')
Check "API keys table lists the local read key" ((Section $html "api-keys-table") -match 'Local read key')
Check "change password form is shown" ($html -match 'data-testid="settings-account"')
Check "project card shows the public key and the new project form" ((Section $html "project-info") -match 'pk_dev_local' -and $html -match 'data-testid="create-project"')
Check "the owner manages the recommendation secret on the project card" ((Section $html "recommendation-secret") -match 'Recommendation secret' -and (Section $html "recommendation-secret") -match '>(Rotate|Generate)<')
$html = Dom "#/settings" "document.querySelector('[data-testid=autocapture-settings] .switch')"
Check "autocapture card shows the toggle and the SDK snippet" ((Section $html "autocapture-settings") -match 'Collect autocapture events' -and (Section $html "autocapture-settings") -match 'ReapDeepAutocapture.enable')

Start-Sleep -Seconds 30
Write-Host "`n7b) Heatmaps"
$html = Dom "#/heatmaps?range=24h" "document.querySelector('[data-testid=heatmaps]') && (document.querySelector('.empty-title') || document.querySelector('[data-testid=heatmap-chart]'))"
Check "Heatmaps opens and shows the empty state without autocapture data" ((Section $html "heatmaps") -match 'No clicks in this range' -or (Section $html "heatmaps") -match 'heatmap-canvas')

Write-Host "`n7c) Recordings"
$html = Dom "#/recordings" "(document.querySelector('[data-testid=recordings]') || document.querySelector('.empty-title')) && !document.querySelector('.skeleton')"
Check "Recordings opens with a list or an empty state" (($html -match 'data-testid="recordings"' -and $html -match 'data-recording-session=') -or $html -match 'No recordings in this range')
if ($html -match 'data-recording-session=') {
    $html = Dom "#/recordings" "(function(){const r=document.querySelector('[data-recording-session]');if(!r)return false;if(!window.__rec){window.__rec=1;r.click();return false}const f=document.querySelector('[data-testid=recording-player]');return f&&f.contentDocument&&f.contentDocument.querySelector('.replayer-wrapper')})()"
    Check "Selecting a recording loads the replay player iframe" ($html -match 'data-testid="recording-player"')
}


Write-Host "`n7d) Destinations"
$html = Dom "#/destinations" "document.querySelector('[data-testid=destinations-card]') && !document.querySelector('.skeleton')"
Check "Destinations tab renders with a New destination action" ($html -match 'data-testid="destinations-card"' -and $html -match 'data-testid="new-destination"')
$html = Dom "#/destinations" "(function(){const b=document.querySelector('[data-testid=new-destination]');if(b&&!window.__nd){window.__nd=1;b.click()}return false})() || document.querySelector('[data-testid=destination-editor]')"
Check "the destination editor has a name, type and event picker" ($html -match 'data-testid="destination-editor"' -and $html -match '>Create destination<' -and $html -match 'destination-event')
Check "the destination type select offers ClickHouse and BigQuery" ($html -match '<option value="clickhouse">' -and $html -match '<option value="bigquery">')

Write-Host "`n8) Sign-out"
$html = Dom "#/trends" "(function(){const b=document.querySelector('[data-testid=logout]');if(b&&!window.__out){window.__out=1;b.click()}return false})() || document.querySelector('[data-testid=login-form]')"
Check "Sign out returns to the login screen" ($html -match 'data-testid="login-form"')
$html = Dom "#/trends" "document.querySelector('[data-testid=login-form]')"
Check "session is gone after reload" ($html -match 'data-testid="login-form"')

$bws = New-Object System.Net.WebSockets.ClientWebSocket; $bws.ConnectAsync([uri]$browserWs, [Threading.CancellationToken]::None).Wait(); CdpCall $bws "Browser.close" @{} | Out-Null
Start-Sleep 1; Remove-Item $cdpProfile -Recurse -Force -ErrorAction SilentlyContinue
if ($script:failed -eq 0) { Write-Host "`nPASSED: the dashboard renders real data on every tab" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
