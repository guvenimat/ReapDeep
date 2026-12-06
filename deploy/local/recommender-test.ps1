$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")
Add-Type -AssemblyName System.Net.Http

$envValues = Initialize-LocalEnv
$api = "http://localhost:8001/api/v1"
$reco = "http://localhost:8002"
$tag = "rc" + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$script:failed = 0
function Id([string]$name) { "$name-$tag" }
$A = Id "shirt"; $B = Id "tee"; $C = Id "chinos"; $D = Id "dress"; $E = Id "boots"; $F = Id "scarf"
$G = Id "linen-shirt"; $H = Id "belt"; $I = Id "cap"; $J = Id "wallet"; $K = Id "gloves"

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.CookieContainer = New-Object System.Net.CookieContainer
$session = New-Object System.Net.Http.HttpClient($handler)
$plain = New-Object System.Net.Http.HttpClient

function Send($client, [string]$method, [string]$url, $body = $null, [hashtable]$headers = @{}) {
    $req = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($method)), $url)
    foreach ($h in $headers.Keys) { $req.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($null -ne $body) {
        $text = if ($body -is [string]) { $body } else { ConvertTo-Json $body -Depth 10 -Compress }
        $req.Content = New-Object System.Net.Http.StringContent($text, [Text.Encoding]::UTF8, "application/json")
    }
    $r = $client.SendAsync($req).Result
    $t = $r.Content.ReadAsStringAsync().Result
    [pscustomobject]@{ Status = [int]$r.StatusCode; CacheControl = "$($r.Headers.CacheControl)"; Json = $(if ($t) { try { $t | ConvertFrom-Json } catch { $null } } else { $null }) }
}
function S([string]$method, [string]$path, $body = $null) { Send $session $method "$api$path" $body @{ "X-Project-Id" = "$($project.id)" } }
function K([string]$key, [string]$method, [string]$path, $body = $null) { Send $plain $method "$api$path" $body @{ Authorization = "Bearer $key" } }
function Reco([string]$query) { Send $plain GET "$reco/recommend?api_key=$($project.public_key)&$query" }
function Ids($response) { return ,@($response.Json.items | ForEach-Object { $_.item_id }) }
function TryCapture([string]$batchJson) {
    $content = New-Object System.Net.Http.StringContent(('{"api_key":"' + $project.public_key + '","batch":' + $batchJson + '}'), [Text.Encoding]::UTF8, "text/plain")
    $r = $plain.PostAsync("http://localhost:8000/capture", $content).Result
    return [int]$r.StatusCode
}
function Capture([string]$batchJson) {
    $status = TryCapture $batchJson
    if ($status -ne 202) { throw "capture HTTP $status" }
}
function Events([string]$distinctId, [string]$event, [string[]]$items) {
    ($items | ForEach-Object { "{`"event`":`"$event`",`"distinct_id`":`"$distinctId`",`"properties`":{`"item_id`":`"$_`"}}" }) -join ","
}
function WaitFor([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (& $cond) { return $true }; Start-Sleep 2 } until ((Get-Date) -gt $deadline)
    return [bool](& $cond)
}

$login = '{"email":"' + $envValues.ADMIN_EMAIL + '","password":"' + $envValues.ADMIN_PASSWORD + '"}'
if ((Send $session POST "$api/auth/login" $login).Status -ne 200) { throw "login failed (rate limited? wait a minute)" }

$project = $null
try {
    $project = (Send $session POST "$api/projects" @{ name = "Recommender $tag" } @{ "X-Project-Id" = "1" }).Json
    if (-not $project.id -or -not $project.public_key) { throw "project could not be created" }
    $readKey = (S POST "/api-keys" @{ name = "Read $tag"; scope = "read" }).Json.key
    $accepted = WaitFor { (TryCapture ('[{"event":"test_probe","distinct_id":"probe-' + $tag + '"}]')) -eq 202 } 60
    if (-not $accepted) { throw "ingestion did not accept the new project key" }

    Write-Host "`n1) Catalog (tag: $tag)"
    $ck = (S POST "/api-keys" @{ name = "Catalog $tag"; scope = "catalog_write" }).Json
    Check "catalog_write key is created with the ck_ prefix" ($ck.key -like "ck_*" -and $ck.api_key.scope -eq "catalog_write")
    $items = @(
        @{ item_id = $A; title = "Shirt"; category = "apparel-$tag"; price = 49 },
        @{ item_id = $B; title = "Tee"; category = "apparel-$tag"; price = 19 },
        @{ item_id = $C; title = "Chinos"; category = "apparel-$tag"; price = 59 },
        @{ item_id = $D; title = "Dress"; category = "apparel-$tag"; price = 89; in_stock = $false },
        @{ item_id = $E; title = "Boots"; category = "shoes-$tag"; price = 129 },
        @{ item_id = $F; title = "Scarf"; category = "accessories-$tag"; price = 25 }
    )
    $up = K $ck.key PUT "/items" @{ items = $items }
    Check "catalog_write key uploads 6 items" ($up.Status -eq 200 -and $up.Json.upserted -eq 6)
    Check "read key cannot write the catalog -> 403" ((K $readKey PUT "/items" @{ items = @(@{ item_id = "x"; title = "x" }) }).Status -eq 403)
    Check "catalog_write key cannot query analytics -> 403" ((K $ck.key POST "/query/trends" @{ series = @(@{ event = "x" }) }).Status -eq 403)
    Check "catalog_write key can read the catalog" ((K $ck.key GET "/items?search=$tag").Json.total -ge 6)
    Check "invalid item (no title) -> 400" ((K $ck.key PUT "/items" @{ items = @(@{ item_id = "x" }) }).Status -eq 400)
    Check "a javascript: url -> 400" ((K $ck.key PUT "/items" @{ items = @(@{ item_id = "x-$tag"; title = "x"; url = "javascript:alert(1)" }) }).Status -eq 400)

    Write-Host "`n2) Interactions"
    Capture ("[" + ((1..3 | ForEach-Object { Events "p$_-$tag" "product_viewed" @($A, $B) }) -join ",") + "]")
    Capture ("[" + (Events "p4-$tag" "product_viewed" @($A, $D)) + "," + (Events "p5-$tag" "product_viewed" @($A, $D)) + "]")
    Capture ("[" + (Events "anon-$tag" "product_viewed" @($A)) + "]")
    Start-Sleep -Milliseconds 300
    Capture "[{`"event`":`"`$identify`",`"distinct_id`":`"user-$tag`",`"properties`":{`"`$anon_distinct_id`":`"anon-$tag`"}}]"
    Start-Sleep -Milliseconds 300
    Capture ("[" + (Events "user-$tag" "product_viewed" @($C)) + "," + (Events "p6-$tag" "product_viewed" @($A, $C)) + "]")
    Capture ("[" + (Events "b1-$tag" "purchase" @($A, $E)) + "," + (Events "b2-$tag" "purchase" @($A, $E)) + "]")
    Capture ("[" + (Events "p7-$tag" "product_viewed" @($F)) + "," + (Events "p8-$tag" "product_viewed" @($F)) + "]")

    $ready = WaitFor {
        $item = (S GET "/items/$A").Json
        $script:detail = $item
        $co = @($item.co_viewed | ForEach-Object { $_.item_id })
        $co -contains $B -and $co -contains $C -and $co -contains $D -and
            @($item.bought_together | Where-Object { $_.item_id -eq $E }).Count -ge 1 -and
            (Ids (Reco "model=popular&category=accessories-$tag")) -contains $F
    } 180
    Check "worker calculated co_viewed and bought_together for the new items" $ready
    $co = @($detail.co_viewed | ForEach-Object { $_.item_id })
    Check "co_viewed for shirt: tee first (3 people), then chinos and dress -> $($co -join ', ')" ($co[0] -eq $B -and $co -contains $C -and $co -contains $D)
    Check "anonymous view before identify counts for the merged person (shirt-chinos needs both of them)" ($co -contains $C)
    Check "bought_together for shirt: boots" (@($detail.bought_together | ForEach-Object { $_.item_id }) -contains $E)
    Check "catalog detail carries the same reasons" ($detail.co_viewed[0].reason -eq "Often viewed together with Shirt" -and @($detail.bought_together | Where-Object { $_.item_id -eq $E })[0].reason -eq "Often bought together with Shirt")
    $models = (S GET "/recommendations/models").Json.models
    Check "all six models have a calculation" (@($models).Count -eq 6)

    Write-Host "`n3) Public Recommender"
    $served = WaitFor { (Ids (Reco "model=co_viewed&item_id=$A&limit=3"))[0] -eq $B } 30
    $r = Reco "model=co_viewed&item_id=$A&limit=3"
    $ids = Ids $r
    Check "co_viewed: tee and chinos, never the out-of-stock dress or the item itself -> $($ids -join ', ')" ($served -and $ids[0] -eq $B -and $ids -contains $C -and $ids -notcontains $D -and $ids -notcontains $A)
    Check "co_viewed reason names the source item" ($r.Json.items[0].reason -eq "Often viewed together with Shirt")
    $pop = Reco "model=popular&limit=1"
    Check "popular reason is fixed" ($pop.Json.items[0].reason -eq "Popular in the last 30 days")
    $long = Reco "model=co_viewed&item_id=$A&limit=6"
    Check "a short list is filled with popular items, marked as such -> $((Ids $long) -join ', ')" ((Ids $long) -contains $F -and @($long.Json.items | Where-Object { $_.item_id -eq $F })[0].source -eq "popular" -and $long.Json.items[0].source -eq "co_viewed")
    Check "items carry catalog fields (title, price, category)" ($r.Json.items[0].title -eq "Tee" -and $r.Json.items[0].price -eq 19)
    Check "bought_together: boots" (WaitFor { (Ids (Reco "model=bought_together&item_id=$A&limit=1")) -contains $E } 30)
    Check "category filter on popular" (@((Reco "model=popular&category=shoes-$tag").Json.items | Where-Object { $_.category -ne "shoes-$tag" }).Count -eq 0)
    $Z = "rc-z-$tag"
    $null = K $ck.key PUT "/items" @{ items = @(@{ item_id = $Z; title = "Scarf"; category = "accessories-$tag"; price = 25 }) }
    Capture ("[" + ((1..3 | ForEach-Object { Events "z$_-$tag" "product_viewed" @($Z) }) -join ",") + "]")
    $zPopular = WaitFor { (Ids (Reco "model=popular&category=accessories-$tag")) -contains $Z } 180
    $deletedAt = [DateTime]::UtcNow
    $null = S DELETE "/items/$Z"
    $zGone = WaitFor {
        $run = @((S GET "/recommendations/models").Json.models | Where-Object { $_.model -eq "popular" })[0]
        $run -and ([DateTime]$run.calculated_at).ToUniversalTime() -gt $deletedAt -and (Ids (Reco "model=popular&limit=50")) -notcontains $Z
    } 180
    Check "a deleted catalog item leaves the popular candidates" ($zPopular -and $zGone)
    $null = K $ck.key PUT "/items" @{ items = @(@{ item_id = $B; title = "Tee"; category = "apparel-$tag"; price = 19; in_stock = $false }) }
    $dropped = WaitFor { (Ids (Reco "model=co_viewed&item_id=$A&limit=3")) -notcontains $B } 30
    Check "an item going out of stock disappears without recalculation" $dropped
    Check "unknown public key -> 401" ((Send $plain GET "$reco/recommend?api_key=pk_nope").Status -eq 401)
    Check "co_viewed without item_id -> 400" ((Reco "model=co_viewed").Status -eq 400)
    Check "unknown model -> 400" ((Reco "model=collaborative").Status -eq 400)

    Write-Host "`n3b) Model variants and serving options"
    $gear = "gear-$tag"
    $more = @(
        @{ item_id = $G; title = "Shirt Linen"; category = "apparel-$tag"; price = 49 },
        @{ item_id = $H; title = "Belt"; category = $gear; price = 30 },
        @{ item_id = $I; title = "Cap"; category = $gear; price = 20 },
        @{ item_id = $J; title = "Wallet"; category = $gear; price = 40 },
        @{ item_id = $K; title = "Gloves"; category = $gear; price = 25 }
    )
    Check "five more items for the variants" ((K $ck.key PUT "/items" @{ items = $more }).Json.upserted -eq 5)
    function InSession([string]$distinctId, [string]$session, [string]$event, [string[]]$items) {
        ($items | ForEach-Object { "{`"event`":`"$event`",`"distinct_id`":`"$distinctId`",`"properties`":{`"item_id`":`"$_`",`"`$session_id`":`"$session`"}}" }) -join ","
    }
    $variantEvents = @(1..3 | ForEach-Object { InSession "s$_-$tag" "ss$_-$tag" "product_viewed" @($H, $I) })
    $variantEvents += @(1..2 | ForEach-Object { (InSession "t$_-$tag" "ta$_-$tag" "product_viewed" @($H)) + "," + (InSession "t$_-$tag" "tb$_-$tag" "product_viewed" @($K)) })
    $variantEvents += @(1..2 | ForEach-Object { (Events "u$_-$tag" "product_viewed" @($H)) + "," + (Events "u$_-$tag" "purchase" @($J)) })
    Capture ("[" + ($variantEvents -join ",") + "]")
    $variantsReady = WaitFor {
        $s = Ids (Reco "model=co_viewed_session&item_id=$H&limit=3")
        $c = Ids (Reco "model=co_viewed&item_id=$H&limit=3")
        $w = Ids (Reco "model=co_viewed_weighted&item_id=$H&limit=3")
        $s.Count -gt 0 -and $s[0] -eq $I -and $c -contains $J -and $w.Count -gt 0 -and $w[0] -eq $J
    } 180
    Check "worker calculated the weighted and session variants" $variantsReady
    $plainCo = Ids (Reco "model=co_viewed&item_id=$H&limit=3")
    $weighted = Ids (Reco "model=co_viewed_weighted&item_id=$H&limit=3")
    Check "co_viewed for the belt: cap first (3 people viewed both) -> $($plainCo -join ', ')" ($plainCo[0] -eq $I -and $plainCo -contains $J -and $plainCo -contains $K)
    Check "co_viewed_weighted for the belt: wallet first (2 people bought it after viewing the belt) -> $($weighted -join ', ')" ($weighted[0] -eq $J -and $weighted -contains $I)
    $sessionItems = Reco "model=co_viewed_session&item_id=$H&limit=3"
    $sessionIds = Ids $sessionItems
    Check "co_viewed_session for the belt: cap (same visit), not gloves (other visits) or the wallet (no session) -> $($sessionIds -join ', ')" ($sessionIds[0] -eq $I -and @($sessionItems.Json.items | Where-Object { $_.source -eq "co_viewed_session" }).Count -eq 1)
    $capped = Reco "model=co_viewed&item_id=$H&limit=4&max_per_category=1"
    $cats = @($capped.Json.items | ForEach-Object { $_.category })
    Check "max_per_category=1: one item per category -> $($cats -join ', ')" ($capped.Status -eq 200 -and @($cats).Count -ge 2 -and @($cats | Select-Object -Unique).Count -eq @($cats).Count)
    $cold = Reco "model=co_viewed&item_id=$G&limit=2&fallback=content"
    Check "fallback=content: a cold item gets the shirt (same category, shared title word, same price) first -> $((Ids $cold) -join ', ')" ((Ids $cold)[0] -eq $A -and $cold.Json.items[0].source -eq "content")
    Check "content reason names the source and category" ($cold.Json.items[0].reason -eq "Similar to Shirt Linen in apparel-$tag")
    Check "without fallback=content a cold item gets popular items" ((Reco "model=co_viewed&item_id=$G&limit=2").Json.items[0].source -eq "popular")
    Check "max_per_category=0 -> 400" ((Reco "model=popular&max_per_category=0").Status -eq 400)
    Check "unknown fallback -> 400" ((Reco "model=co_viewed&item_id=$H&fallback=random").Status -eq 400)
    Check "co_viewed_session without item_id -> 400" ((Reco "model=co_viewed_session").Status -eq 400)

    Write-Host "`n4) Quality endpoint"
    $q = S POST "/recommendations/evaluate?k=10"
    Check "hit rate endpoint answers with counts and rates" ($q.Status -eq 200 -and $null -ne $q.Json.cases -and $q.Json.k -eq 10)
    Check "hit rate covers the weighted and session variants" ($null -ne $q.Json.co_viewed_weighted_hit_rate -and $null -ne $q.Json.co_viewed_session_hit_rate)
    Check "read key cannot run the evaluation -> 403" ((K $readKey POST "/recommendations/evaluate").Status -eq 403)

    Write-Host "`n4b) Live performance from recommendation events"
    $place = "pdp-$tag"
    function At([int]$minutesAgo) { [DateTime]::UtcNow.AddMinutes(-$minutesAgo).ToString("o") }
    function Rec([string]$distinctId, [string]$event, [string]$model, [int]$minutesAgo, [string]$item = $null) {
        $props = "`"model`":`"$model`",`"placement`":`"$place`""
        $props += if ($item) { ",`"item_id`":`"$item`",`"position`":1" } else { ",`"item_ids`":[`"$A`",`"$B`"]" }
        "{`"event`":`"$event`",`"distinct_id`":`"$distinctId`",`"timestamp`":`"$(At $minutesAgo)`",`"properties`":{$props}}"
    }
    function Buy([string]$distinctId, [string]$item, [int]$minutesAgo) {
        "{`"event`":`"purchase`",`"distinct_id`":`"$distinctId`",`"timestamp`":`"$(At $minutesAgo)`",`"properties`":{`"item_id`":`"$item`"}}"
    }
    $recEvents = @(
        (Rec "ra-$tag" "recommendation_shown" "co_viewed" 30), (Rec "ra-$tag" "recommendation_clicked" "co_viewed" 29 $A),
        (Rec "rb-$tag" "recommendation_shown" "co_viewed" 30), (Rec "rb-$tag" "recommendation_clicked" "co_viewed" 29 $B), (Buy "rb-$tag" $B 60),
        (Rec "rc-$tag" "recommendation_shown" "co_viewed" 30), (Rec "rc-$tag" "recommendation_clicked" "co_viewed" 29 $C), (Buy "rx-$tag" $C 20),
        (Rec "rd-$tag" "recommendation_shown" "popular" 30)
    )
    Capture ("[" + ($recEvents -join ",") + "]")
    Capture "[{`"event`":`"`$identify`",`"distinct_id`":`"ru-$tag`",`"properties`":{`"`$anon_distinct_id`":`"ra-$tag`"}}]"
    Capture ("[" + (Buy "ru-$tag" $A 10) + "]")
    $perfRows = $null
    $perfReady = WaitFor {
        $script:perfRows = @((K $readKey GET "/recommendations/performance?days=7").Json.rows | Where-Object { $_.placement -eq $place })
        $cv = @($script:perfRows | Where-Object { $_.model -eq "co_viewed" })[0]
        $cv -and $cv.purchases -eq 1 -and @($script:perfRows).Count -eq 2
    } 90
    $cv = @($perfRows | Where-Object { $_.model -eq "co_viewed" })[0]
    $pop = @($perfRows | Where-Object { $_.model -eq "popular" })[0]
    Check "read key: performance per model and placement (2 rows for this run)" $perfReady
    Check "co_viewed: 3 impressions, 3 clicks, click rate 1" ($cv.impressions -eq 3 -and $cv.clicks -eq 3 -and $cv.click_rate -eq 1)
    Check "co_viewed: 1 purchase (anonymous click, bought after sign-in; earlier or someone else's purchase not counted) -> $($cv.purchases)" ($cv.purchases -eq 1 -and [math]::Abs($cv.purchase_rate - 0.3333) -lt 0.001)
    Check "popular: 1 impression, no clicks, purchase rate empty" ($pop.impressions -eq 1 -and $pop.clicks -eq 0 -and $pop.click_rate -eq 0 -and $null -eq $pop.purchase_rate)
    Check "days outside 7 | 30 | 90 -> 400" ((K $readKey GET "/recommendations/performance?days=14").Status -eq 400)

    Write-Host "`n5) Personalized recommendations"
    Check "a read key cannot create the recommendation secret -> 403" ((K $readKey POST "/project/recommendation-secret").Status -eq 403)
    $secret = (S POST "/project/recommendation-secret").Json.recommendation_secret
    Check "a manager creates the recommendation secret" ($secret -like "rsk_*")
    Check "the project shows the secret to managers only" ((S GET "/project").Json.recommendation_secret -eq $secret -and $null -eq (K $readKey GET "/project").Json.recommendation_secret)
    function Sign([string]$distinctId, [long]$expires) {
        $h = New-Object System.Security.Cryptography.HMACSHA256 (,[Text.Encoding]::UTF8.GetBytes($secret))
        (($h.ComputeHash([Text.Encoding]::UTF8.GetBytes("$distinctId.$expires")) | ForEach-Object { $_.ToString("x2") }) -join "")
    }
    function Soon { [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + 300 }
    function ForYou([string]$distinctId, [long]$expires = (Soon), [string]$signature = $null) {
        if (-not $signature) { $signature = Sign $distinctId $expires }
        Reco "model=for_you&limit=10&distinct_id=$([Uri]::EscapeDataString($distinctId))&expires=$expires&signature=$signature"
    }
    function Personal($response) { return ,@($response.Json.items | Where-Object { $_.source -eq "for_you" } | ForEach-Object { $_.item_id }) }
    $mine = $null
    Check "a signed request returns the person's list: boots, bought with the shirt they viewed" (WaitFor { $script:mine = ForYou "user-$tag"; $script:mine.Status -eq 200 -and (Personal $script:mine) -contains $E } 90)
    Check "viewed items can come back, out-of-stock ones never -> $((Personal $mine) -join ', ')" ((Personal $mine) -contains $A -and (Personal $mine) -contains $C -and (Ids $mine) -notcontains $B -and (Ids $mine) -notcontains $D)
    $personalReasons = @($mine.Json.items | Where-Object { $_.source -eq "for_you" } | ForEach-Object { $_.reason })
    Check "for_you reason is personal without naming history items" ($personalReasons.Count -gt 0 -and @($personalReasons | Where-Object { $_ -ne "Picked for you based on your recent activity" }).Count -eq 0 -and ($personalReasons -join " ") -notmatch "Shirt|Chinos|Boots")
    Check "the response is private and never cached by proxies" ($mine.CacheControl -match "private" -and $mine.CacheControl -match "no-store")
    Check "the anonymous id of the same person gets the same list" (((Ids (ForYou "anon-$tag")) -join ",") -eq ((Ids $mine) -join ","))
    $buyerReco = ForYou "b1-$tag"
    Check "purchased items are never recommended -> $((Ids $buyerReco) -join ', ')" ($buyerReco.Status -eq 200 -and (Ids $buyerReco) -notcontains $A -and (Ids $buyerReco) -notcontains $E)
    $exp = Soon
    Check "a signature for another person -> 401" ((ForYou "user-$tag" $exp (Sign "b1-$tag" $exp)).Status -eq 401)
    $past = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() - 5
    Check "an expired signature -> 401" ((ForYou "user-$tag" $past).Status -eq 401)
    Check "a signature valid for more than an hour -> 400" ((ForYou "user-$tag" ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + 7200)).Status -eq 400)
    Check "for_you without a signature -> 400" ((Reco "model=for_you&distinct_id=user-$tag").Status -eq 400)
    $null = S POST "/deletion-requests" @{ target_type = "distinct_id"; target_id = "user-$tag" }
    Check "after a deletion request the person's history is no longer used" (WaitFor { $r = ForYou "user-$tag"; $r.Status -eq 200 -and (Personal $r).Count -eq 0 } 120)

    foreach ($i in @($A, $B, $C, $D, $E, $F, $G, $H, $I, $J, $K, $Z)) { $null = S DELETE "/items/$i" }
    $null = S DELETE "/api-keys/$($ck.api_key.id)"
    $left = (S GET "/items?search=$tag").Json
    Check "test items deleted -> $(@($left.items).Count) left" (@($left.items).Count -eq 0)
    Check "revoked catalog key -> 401" ((K $ck.key GET "/items").Status -eq 401)
}
finally {
    if ($project) {
        Check "the test project is deleted -> 202" ((Send $session DELETE "$api/project" @{ confirm = $project.name } @{ "X-Project-Id" = "$($project.id)" }).Status -eq 202)
    }
}

if ($script:failed -eq 0) { Write-Host "`nPASSED: all recommender checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
