$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$tag = "rl" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$buy = "buy_$tag"; $act = "act_$tag"
$script:failed = 0

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.CookieContainer = New-Object System.Net.CookieContainer
$session = New-Object System.Net.Http.HttpClient($handler)
$plain = New-Object System.Net.Http.HttpClient

function Send($client, [string]$method, [string]$path, [string]$body = $null, [hashtable]$headers = @{}) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), "$api$path")
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
    $r = $client.SendAsync($req).Result
    $text = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $(if ($text) { try { $text | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function Json($value) { if ($null -eq $value -or $value -is [string]) { $value } else { ConvertTo-Json $value -Depth 12 -Compress } }
function S([string]$method, [string]$path, $body = $null) { Send $session $method $path (Json $body) @{ "X-Project-Id" = "1" } }

$now = (Get-Date).ToUniversalTime()
function Ago([double]$days, [double]$hours = 1) { $now.AddDays(-$days).AddHours(-$hours).ToString("o") }
$script:batch = New-Object System.Collections.ArrayList
function Ev([string]$event, [string]$distinctId, [string]$timestamp, [hashtable]$props = @{}) {
    $null = $script:batch.Add(@{ event = $event; distinct_id = $distinctId; timestamp = $timestamp; properties = $props })
}
function Flush {
    $body = Json @{ api_key = "pk_dev_local"; sent_at = (Get-Date).ToUniversalTime().ToString("o"); batch = @($script:batch) }
    $content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "text/plain")
    $r = $plain.PostAsync("http://localhost:8000/capture", $content).Result
    if ([int]$r.StatusCode -ne 202) { throw "capture HTTP $([int]$r.StatusCode)" }
    $script:batch.Clear()
}
function Buy([string]$distinctId, [double]$days, [string]$order, $amount = 10) {
    $props = @{ amount = $amount; currency = "EUR"; item_id = "sku-1" }
    if ($order) { $props.order_id = $order }
    Ev $buy $distinctId (Ago $days) $props
}
function Orders([string]$distinctId, [double]$lastDays, [int]$count) {
    for ($k = 0; $k -lt $count; $k++) { Buy $distinctId ($lastDays + $k) "o-$distinctId-$k" }
}
function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep 2 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}
function Rfm($extra = @{}) {
    $body = @{ purchase_event = $buy }
    foreach ($k in $extra.Keys) { $body[$k] = $extra[$k] }
    S POST "/query/rfm" $body
}
function Segment($rfm, [string]$key) { @($rfm.segments | Where-Object { $_.key -eq $key })[0] }

$login = '{"email":"' + $envValues.ADMIN_EMAIL + '","password":"' + $envValues.ADMIN_PASSWORD + '"}'
if ((Send $session POST "/auth/login" $login).Status -ne 200) { throw "login failed (rate limited? wait a minute)" }

Write-Host "`n1) Test data (tag: $tag)"
$c = 1..10 | ForEach-Object { "c$($_)_$tag" }
Orders $c[0] 300 1
Orders $c[1] 250 5
Orders $c[2] 200 1
$anon4 = "anon4_$tag"
Buy $anon4 151 "o-c4-a"
Buy $anon4 152 "o-c4-b"
Orders $c[4] 100 1
Orders $c[5] 60 2
Orders $c[6] 30 1
Buy $c[6] 30 "o-$($c[6])-0" "abc"
Orders $c[7] 20 3
Buy $c[7] 23 $null
Orders $c[8] 5 1
Buy $c[8] 5 "o-$($c[8])-0" -5
Orders $c[9] 1 6
Buy $c[9] 1 "o-$($c[9])-0"

$p = 1..5 | ForEach-Object { "p$($_)_$tag" }
foreach ($d in 0..4) { Ev $act $p[0] (Ago $d 0.02) }
Ev $act $p[1] (Ago 10 0.02); Ev $act $p[1] (Ago 2 0.02)
Ev $act $p[2] (Ago 4 0.02)
Ev $act $p[3] (Ago 100 0.02); Ev $act $p[3] (Ago 0 0.02)
$anon5 = "anon5_$tag"
Ev $act $anon5 (Ago 3 0.02)
Flush
Start-Sleep -Milliseconds 300
Ev "`$identify" $c[3] (Ago 151 0.5) @{ "`$anon_distinct_id" = $anon4 }
Ev "`$identify" $p[4] (Ago 2 0.5) @{ "`$anon_distinct_id" = $anon5 }
Flush
Start-Sleep -Milliseconds 300
Buy $c[3] 150 "o-c4-c"
Ev $act $p[4] (Ago 2 0.02)
Flush

$ready = WaitFor { $script:r = (Rfm).Json; $script:r.customers -eq 10 -and $script:r.revenue -eq 260 -and (Segment $script:r "at_risk").persons -eq 1 } 120
Check "data ready: 10 customers (anonymous + identified purchases of c4 merged into one person) -> $($r.customers)" $ready

Write-Host "`n2) RFM scores and segments"
$expected = [ordered]@{
    lost = 1; cant_lose = 1; hibernating = 1; at_risk = 1; about_to_sleep = 1; need_attention = 1
    promising = 1; loyal = 1; new_customers = 1; champions = 1; potential_loyalist = 0
}
$actual = ($expected.Keys | ForEach-Object { "$_=$((Segment $r $_).persons)" }) -join " "
Check "every customer lands in its expected segment ($actual)" (@($expected.Keys | Where-Object { (Segment $r $_).persons -ne $expected[$_] }).Count -eq 0)
$cell = @($r.grid | Where-Object { $_.r -eq 2 -and $_.f -eq 4 })[0]
Check "c4 (3 orders over two ids, 150 days ago) is R2 F4 -> at_risk: $($cell.persons) in $($cell.segment)" ($cell.persons -eq 1 -and $cell.segment -eq "at_risk")
Check "five single-order customers share F1 (ties share a score)" ((@($r.grid | Where-Object { $_.f -eq 1 }) | Measure-Object persons -Sum).Sum -eq 5)
$champ = Segment $r "champions"
Check "champions: one order with two items counts once -> 6 orders, 70 EUR -> $($champ.avg_frequency) orders, $($champ.avg_monetary)" ($champ.avg_frequency -eq 6 -and $champ.avg_monetary -eq 70)
Check "champions recency is 1 day -> $($champ.avg_recency_days)" ($champ.avg_recency_days -eq 1)
Check "loyal: purchase without order_id is its own order -> 4 orders -> $((Segment $r 'loyal').avg_frequency)" ((Segment $r "loyal").avg_frequency -eq 4)
Check "negative and non-numeric amounts are ignored: new customers 10, promising 10" ((Segment $r "new_customers").avg_monetary -eq 10 -and (Segment $r "promising").avg_monetary -eq 10)
Check "total revenue 260 EUR, single currency -> $($r.revenue) $($r.currencies -join ',')" ($r.revenue -eq 260 -and @($r.currencies).Count -eq 1 -and $r.currencies[0] -eq "EUR")
Check "R5 threshold: last purchase 1-5 days ago -> $($r.thresholds.recency[4].min)-$($r.thresholds.recency[4].max)" ($r.thresholds.recency[4].min -eq 1 -and $r.thresholds.recency[4].max -eq 5)

$r90 = (Rfm @{ window_days = 90 }).Json
Check "90-day window keeps the 5 customers who bought in the last 90 days -> $($r90.customers)" ($r90.customers -eq 5)
Check "window_days 30 -> 400" ((Rfm @{ window_days = 30 }).Status -eq 400)
Check "invalid amount property -> 400" ((Rfm @{ amount_property = "bad'name" }).Status -eq 400)
$filtered = (Rfm @{ filters = @(@{ scope = "event"; property = "order_id"; op = "contains"; value = $c[9] }) }).Json
Check "event filter limits the report to matching purchases -> $($filtered.customers)" ($filtered.customers -eq 1)
$ex = (Rfm @{ explain = $true }).Json
Check "explain: LEFT JOIN on person_distinct_ids, no INNER JOIN, no NTILE" ($ex.sql[0] -match "LEFT JOIN analytics.person_distinct_ids" -and $ex.sql[0] -notmatch "INNER JOIN" -and $ex.sql[0] -notmatch "NTILE")

Write-Host "`n3) RFM segment as a cohort"
$def = @{ groups = @(@{ conditions = @(@{ type = "rfm_segment"; segments = @("champions", "loyal"); within_days = 365; event = $buy }) }) }
$prev = S POST "/cohorts/preview" @{ definition = $def }
Check "preview champions + loyal -> 2 -> $($prev.Json.persons)" ($prev.Json.persons -eq 2)
$withNeg = @{ groups = @(@{ conditions = @(@{ type = "rfm_segment"; segments = @("champions", "loyal"); event = $buy }, @{ type = "not_performed_event"; event = $buy; within_days = 10 }) }) }
Check "rfm segment and did not buy in 10 days -> 1 (loyal) -> $((S POST '/cohorts/preview' @{ definition = $withNeg }).Json.persons)" ((S POST "/cohorts/preview" @{ definition = $withNeg }).Json.persons -eq 1)
Check "unknown segment -> 400" ((S POST "/cohorts/preview" @{ definition = @{ groups = @(@{ conditions = @(@{ type = "rfm_segment"; segments = @("vip") }) }) } }).Status -eq 400)
$cohort = (S POST "/cohorts" @{ name = "RFM test $tag"; kind = "dynamic"; definition = @{ groups = @(@{ conditions = @(@{ type = "rfm_segment"; segments = @("at_risk"); event = $buy }) }) } }).Json
$ok = WaitFor { $script:cs = (S GET "/cohorts/$($cohort.id)").Json; $script:cs.status -eq "ready" -and $null -ne $script:cs.calculated_at } 90
Check "worker materializes the at_risk cohort -> $($cs.member_count) member" ($ok -and $cs.member_count -eq 1)
$members = (S GET "/cohorts/$($cohort.id)/persons").Json.persons
Check "the member is c4's person with both distinct_ids" (@($members).Count -eq 1 -and @($members[0].distinct_ids) -contains $anon4 -and @($members[0].distinct_ids) -contains $c[3])
$inCohort = (Rfm @{ filters = @(@{ scope = "cohort"; property = "$($cohort.id)"; op = "in" }) }).Json
Check "cohort filter on the RFM report -> 1 customer, scored only against itself -> $($inCohort.customers)" ($inCohort.customers -eq 1)

Write-Host "`n3b) Segment movement and a person's RFM"
$mig = (S POST "/query/rfm/migration" @{ purchase_event = $buy; period_days = 30 }).Json
$fromNone = ($mig.rows | Where-Object { $_.from -eq "none" } | Measure-Object persons -Sum).Sum
$fromSeg = ($mig.rows | Where-Object { $_.from -ne "none" } | Measure-Object persons -Sum).Sum
$toNone = ($mig.rows | Where-Object { $_.to -eq "none" } | Measure-Object persons -Sum).Sum
Check "30 days ago 7 of the 10 were customers; c8, c9 and c10 are new -> $fromSeg / $fromNone" ($fromSeg -eq 7 -and $fromNone -eq 3 -and -not $toNone)
Check "period_days 14 -> 400" ((S POST "/query/rfm/migration" @{ purchase_event = $buy; period_days = 14 }).Status -eq 400)
function SleepCleanups {
    $out = & docker exec reapdeep-starrocks sh -c "grep -c __MySqlConnector__Sleep /data/deploy/starrocks/fe/log/fe.audit.log" 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $out) { return 0 }
    return [int]$out
}
$cleanupsBefore = SleepCleanups
$since = (Get-Date).ToUniversalTime().AddSeconds(-1).ToString("o")
foreach ($delay in 20, 40, 60, 90, 120) {
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, "$api/query/rfm/migration")
    $req.Headers.Add("X-Project-Id", "1")
    $req.Content = New-Object System.Net.Http.StringContent((Json @{ purchase_event = $buy; period_days = 90 }), [Text.Encoding]::UTF8, "application/json")
    $cts = New-Object System.Threading.CancellationTokenSource
    $cts.CancelAfter($delay)
    try { $null = $session.SendAsync($req, $cts.Token).Result } catch { }
}
Start-Sleep 2
$aborted = (SleepCleanups) - $cleanupsBefore
$failures = @(cmd /c "docker logs reapdeep-query-api --since $since 2>&1" | Select-String "StarRocks query failed|Unexpected input '@'").Count
Check "client-aborted migration requests reached StarRocks ($aborted canceled) and logged no query failure -> $failures" ($aborted -gt 0 -and $failures -eq 0)
Check "the next migration request succeeds" ((S POST "/query/rfm/migration" @{ purchase_event = $buy; period_days = 30 }).Status -eq 200)
$pr = (S GET "/persons/$($c[9])/rfm?purchase_event=$buy").Json
Check "person RFM: c10 is a Champion with 6 orders and 70 spent -> $($pr.segment) $($pr.orders) $($pr.monetary)" ($pr.segment -eq "champions" -and $pr.orders -eq 6 -and $pr.monetary -eq 70 -and $pr.r -eq 5)
$c4Person = @((S GET "/cohorts/$($cohort.id)/persons").Json.persons)[0].id
$pr4 = (S GET "/persons/$c4Person/rfm?purchase_event=$buy").Json
Check "person RFM by person id merges anonymous orders: c4 at_risk with 3 orders -> $($pr4.segment) $($pr4.orders)" ($pr4.segment -eq "at_risk" -and $pr4.orders -eq 3)
Check "a person without purchases has no segment" ($null -eq (S GET "/persons/p1_$tag/rfm?purchase_event=$buy").Json.segment)

Write-Host "`n4) Lifecycle"
$tz = [TimeZoneInfo]::FindSystemTimeZoneById("Turkey Standard Time")
$today = [TimeZoneInfo]::ConvertTimeFromUtc($now, $tz).Date
function Lifecycle($extra = @{}) {
    $body = @{ event = $act; period = "day"; date_from = $today.AddDays(-4).ToString("yyyy-MM-dd"); date_to = $today.ToString("yyyy-MM-dd") }
    foreach ($k in $extra.Keys) { $body[$k] = $extra[$k] }
    S POST "/query/lifecycle" $body
}
function Row($p) { "$($p.new)/$($p.returning)/$($p.resurrecting)/$($p.dormant)" }
$ok = WaitFor { $script:lc = (Lifecycle).Json; (Row @($script:lc.periods)[1]) -eq "1/1/0/1" -and (Row @($script:lc.periods)[2]) -eq "0/2/1/0" } 90
$rows = @($lc.periods | ForEach-Object { Row $_ })
Write-Host "  periods (new/returning/resurrecting/dormant): $($rows -join '  ')"
Check "five daily periods" ($rows.Count -eq 5)
Check "day -4: p1 and p3 are new" ($rows[0] -eq "2/0/0/0")
Check "day -3: p5 new (anonymous), p1 returning, p3 dormant" ($rows[1] -eq "1/1/0/1")
Check "day -2: p1 and p5 returning (identified id merged), p2 resurrecting" ($ok -and $rows[2] -eq "0/2/1/0")
Check "day -1: p1 returning, p2 and p5 dormant" ($rows[3] -eq "0/1/0/2")
Check "today: p1 returning, p4 new (last seen 100 days ago, beyond the 90-day look-back)" ($rows[4] -eq "1/1/0/0")
$long = @((Lifecycle @{ lookback_days = 180 }).Json.periods)
Check "with a 180-day look-back p4 is resurrecting, not new -> $(Row $long[4])" ((Row $long[4]) -eq "0/1/1/0")
$weekly = (Lifecycle @{ period = "week"; date_from = $today.AddDays(-20).ToString("yyyy-MM-dd") }).Json
Check "weekly periods start on Monday" (@($weekly.periods | Where-Object { ([DateTime]$_.start).DayOfWeek -ne "Monday" }).Count -eq 0)
$monthly = (Lifecycle @{ period = "month"; date_from = $today.AddDays(-40).ToString("yyyy-MM-dd") }).Json
Check "monthly periods start on the 1st" (@($monthly.periods | Where-Object { ([DateTime]$_.start).Day -ne 1 }).Count -eq 0)
Check "lookback_days 3 -> 400" ((Lifecycle @{ lookback_days = 3 }).Status -eq 400)
Check "period hour -> 400" ((Lifecycle @{ period = "hour" }).Status -eq 400)

Write-Host "`n4b) Stickiness"
$st = (S POST "/query/stickiness" @{ event = $act; interval = "day"; date_from = $today.AddDays(-4).ToString("yyyy-MM-dd"); date_to = $today.ToString("yyyy-MM-dd") }).Json
$byDays = @($st.buckets | ForEach-Object { $_.persons }) -join ","
Check "five persons over five days: p2, p3 and p4 on one day, p5 on two (anonymous then identified), p1 on all five -> $byDays" ($st.persons -eq 5 -and $st.total_periods -eq 5 -and $byDays -eq "3,1,0,0,1")
Check "average days active (1+1+1+2+5)/5 = 2" ($st.average_periods -eq 2)
Check "weekly counting and validation" ((S POST "/query/stickiness" @{ event = $act; interval = "week" }).Status -eq 200 -and (S POST "/query/stickiness" @{ interval = "day" }).Status -eq 400 -and (S POST "/query/stickiness" @{ event = $act; interval = "month" }).Status -eq 400)

Write-Host "`n5) Saved insights"
$i1 = S POST "/insights" @{ name = "RFM $tag"; kind = "rfm"; query = @{ window_days = 365; purchase_event = $buy } }
$i2 = S POST "/insights" @{ name = "Lifecycle $tag"; kind = "lifecycle"; query = @{ event = $act; period = "week" } }
$i3 = S POST "/insights" @{ name = "Stickiness $tag"; kind = "stickiness"; query = @{ event = $act; interval = "day"; filters = @() } }
$i4 = S POST "/insights" @{ name = "Web $tag"; kind = "web"; query = @{ filters = @(); pages = "top"; sources = "referring_domain"; devices = "device_type" } }
Check "rfm, lifecycle, stickiness and web insights can be saved" ($i1.Status -eq 201 -and $i2.Status -eq 201 -and $i3.Status -eq 201 -and $i4.Status -eq 201)

Write-Host "`n6) Refunds"
$refunder = "refunder_$tag"
Buy $refunder 3 "o-ref-$tag" 100
Ev "refund" $refunder (Ago 1) @{ amount = 40; order_id = "o-ref-$tag"; item_id = "sku-1" }
Ev "refund" $refunder (Ago 0.5) @{ amount = 5; order_id = "o-old-$tag"; item_id = "sku-1" }
Flush
$refunded = $null
$seen = WaitFor { $script:refunded = (S GET "/persons/$refunder/rfm?purchase_event=$buy").Json; $script:refunded.monetary -eq 55 } 60
Check "a refund lowers the spend (100 - 40 - 5 = 55) -> $($refunded.monetary)" $seen
Check "but never counts as an order or as the last purchase -> $($refunded.orders) orders, $($refunded.recency_days) days" ($refunded.orders -eq 1 -and $refunded.recency_days -eq 3)

Write-Host "`n7) Currency conversion"
$cur = "cur_$tag"
$curUsd = "cur_usd_$tag"
$curGbp = "cur_gbp_$tag"
Ev $cur $curUsd (Ago 2) @{ amount = 100; currency = "USD"; item_id = "cur-$tag" }
Ev $cur $curGbp (Ago 2) @{ amount = 50; currency = "gbp"; item_id = "cur-$tag" }
Ev $cur $curGbp (Ago 3) @{ amount = 20; item_id = "cur-$tag" }
Flush
function SetCurrency($base, $rates) { S PUT "/project/currency" @{ base_currency = $base; rates = $rates } }
$rawOk = WaitFor { $script:curRaw = (Rfm @{ purchase_event = $cur }).Json; $script:curRaw.customers -eq 2 -and $script:curRaw.revenue -eq 170 } 120
Check "without a base currency raw amounts sum to 170 -> $($curRaw.revenue)" $rawOk
try {
    $set = SetCurrency "EUR" @(@{ currency = "USD"; rate = 0.9 })
    Check "base currency EUR with a USD rate is saved -> $($set.Json.base_currency)" ($set.Status -eq 200 -and $set.Json.base_currency -eq "EUR")
    $usdOk = WaitFor { $script:curUsdReport = (Rfm @{ purchase_event = $cur }).Json; $script:curUsdReport.revenue -eq 110 -and @($script:curUsdReport.unconverted_currencies).Count -eq 1 } 60
    Check "USD converts at 0.9 and the currency-less amount stays 20 -> $($curUsdReport.revenue)" ($usdOk -and $curUsdReport.revenue -eq 110)
    Check "the currency without a rate is reported: $($curUsdReport.unconverted_currencies -join ',')" (@($curUsdReport.unconverted_currencies) -contains "GBP")
    $personCur = (S GET "/persons/$curUsd/rfm?purchase_event=$cur").Json
    Check "person RFM is in the base currency -> $($personCur.monetary) $($personCur.base_currency)" ($personCur.monetary -eq 90 -and $personCur.base_currency -eq "EUR")
    $null = SetCurrency "EUR" @(@{ currency = "USD"; rate = 0.9 }, @{ currency = "GBP"; rate = 1.2 })
    $allOk = WaitFor { $script:curAll = (Rfm @{ purchase_event = $cur }).Json; $script:curAll.revenue -eq 170 -and @($script:curAll.unconverted_currencies).Count -eq 0 } 60
    Check "adding the GBP rate turns 50 into 60 and clears the warning -> $($curAll.revenue)" $allOk
    $bad = SetCurrency "EUR" @(@{ currency = "USD"; rate = 0 })
    Check "a zero rate is rejected with the catalog code -> $($bad.Json.code)" ($bad.Status -eq 400 -and $bad.Json.code -eq "currency.invalid_rate")
    $bad = SetCurrency "EUR" @(@{ currency = "EURO"; rate = 1 })
    Check "a non-ISO code is rejected with the catalog code -> $($bad.Json.code)" ($bad.Status -eq 400 -and $bad.Json.code -eq "currency.invalid_currency")
    $bad = SetCurrency "EUR" @(@{ currency = "USD"; rate = 1 }, @{ currency = " usd "; rate = 2 })
    Check "a duplicate code is rejected with the catalog code -> $($bad.Json.code)" ($bad.Status -eq 400 -and $bad.Json.code -eq "currency.duplicate_currency")
    if ($envValues.READ_API_KEY) {
        $denied = Send $plain PUT "/project/currency" (Json @{ base_currency = "EUR"; rates = @() }) -headers @{ Authorization = "Bearer $($envValues.READ_API_KEY)" }
        Check "a read key cannot change currency settings -> 403" ($denied.Status -eq 403)
    }
}
finally {
    $restored = SetCurrency $null @()
    Check "currency settings are cleared for the next run" ($restored.Status -eq 200 -and $null -eq $restored.Json.base_currency -and @($restored.Json.rates).Count -eq 0)
}

Write-Host "`n8) Cleanup"
$null = S DELETE "/cohorts/$($cohort.id)"
foreach ($i in @($i1, $i2, $i3, $i4)) { if ($i.Json.id) { $null = S DELETE "/insights/$($i.Json.id)" } }

if ($script:failed -eq 0) { Write-Host "`nPASSED: all RFM and lifecycle checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
