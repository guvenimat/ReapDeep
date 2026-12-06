# @reapdeep/js

ReapDeep web SDK. ~3.1 KB gzip (budget 3.5 KB), no dependencies.

## Usage

```html
<script src="https://cdn.example.com/reapdeep.min.js"></script>
<script>
  const rd = reapdeep.init('pk_...', { apiHost: 'https://ingest.example.com' })
</script>
```

```js
import { init } from '@reapdeep/js'
const rd = init('pk_...', { apiHost: 'https://ingest.example.com' })

rd.capture('purchase', { product: 'Pro plan', amount: 499 })
rd.identify('user_123', { email: 'a@example.com' })
rd.setPersonProperties({ plan: 'pro' }, { first_seen: '2026-11-01' }, ['trial_ends'])
rd.group('company', 'acme', { plan: 'pro' })
rd.register({ plan: 'pro' })
rd.reset()
```

### Autocapture

Autocapture is a separate entry point so the main SDK keeps its size budget. It uses only the main instance's `capture()`, so identity, `$session_id`, super properties and batching stay the same:

```html
<script src="https://cdn.example.com/reapdeep.min.js"></script>
<script src="https://cdn.example.com/reapdeep-autocapture.min.js"></script>
<script>
  const rd = reapdeep.init('pk_...', { apiHost: 'https://ingest.example.com' })
  ReapDeepAutocapture.enable(rd, { clicks: true, forms: true, rageclicks: true })
</script>
```

```js
import { init } from '@reapdeep/js'
import { enableAutocapture } from '@reapdeep/js/autocapture'

const rd = init('pk_...', { apiHost: 'https://ingest.example.com' })
const disable = enableAutocapture(rd, { maxEventsPerPage: 300 })
```

It records `$autocapture` events for clicks, form submits and input changes, plus `$rageclick` for three clicks within one second and 30 pixels. It never reads input, textarea, select or contenteditable values. Elements inside `.rd-no-capture` or `[data-rd-no-capture]` and password inputs are ignored. The project must also enable autocapture in Settings; when it is off, ingestion silently drops `$autocapture` and `$rageclick` events, keeping the rest of the batch and counting the dropped events as received, not rejected.

| Option | Default | |
|---|---|---|
| `clicks` | `true` | Click events |
| `forms` | `true` | Submit and change events |
| `rageclicks` | `true` | `$rageclick` for click bursts |
| `maxEventsPerPage` | `300` | Emitted autocapture events per page before it stops |

Selector-based actions are not part of this release. To analyse one selector, use a Trends filter on `$el_selector`.

### Commerce and recommendations

Events about products carry `item_id` (the catalog key). Send one `purchase` event per item; `trackPurchase` does that and links them with `order_id`. Refunds are usually sent from the store's server as `refund` events with the same `order_id`, `item_id` and a positive `amount`.

```js
const rd = init('pk_...', { apiHost: 'https://ingest.example.com', recommendHost: 'https://reco.example.com' })

rd.capture('product_viewed', { item_id: 'linen-shirt', price: 49 })
rd.capture('add_to_cart', { item_id: 'linen-shirt' })
rd.trackPurchase([{ item_id: 'linen-shirt', price: 49, quantity: 1 }, { item_id: 'wool-scarf', price: 29 }], 'order-1001', { currency: 'EUR' })

const similar = await rd.recommend({ model: 'co_viewed', itemId: 'linen-shirt', limit: 8 })
const popularShoes = await rd.recommend({ model: 'popular', category: 'shoes' })
```

Search events follow the same convention, so funnels such as search → result click → product view → purchase work on `item_id`:

```js
rd.capture('search_performed', { query: 'linen dress', results: 85, category: 'women', sort: 'relevance', page: 1 })
rd.capture('search_result_clicked', { query: 'linen dress', item_id: 'linen-shirt', position: 3 })
rd.capture('search_suggestion_clicked', { query: 'lin', type: 'product', value: 'linen-shirt' })
```

To measure how recommendations perform, report what was shown and what was clicked. `model` is the list's model, `placement` is where it appears on the site (any short name such as `product_page`, `home` or `cart`), and `sourceItemId` the item a similar-items list was built for:

```js
const context = { model: 'co_viewed', placement: 'product_page', sourceItemId: 'linen-shirt' }
rd.trackRecommendationShown(context, similar.map((i) => i.item_id))
rd.trackRecommendationClicked(context, 'wool-scarf', 2)
```

They send `recommendation_shown` (`model`, `placement`, `source_item_id`, `item_ids`) and `recommendation_clicked` (`model`, `placement`, `source_item_id`, `item_id`, `position`, 1-based). Server-rendered or native lists can send the same events through the Ingestion API. `GET /api/v1/recommendations/performance` reports impressions, clicks, click rate and purchases of a clicked item by the same person within 7 days, per model and placement.

Models: `popular`, `trending`, `co_viewed`, `bought_together`, `co_viewed_weighted` and `co_viewed_session` (the last four need `itemId`). Only items that are in the catalog and in stock are returned; each item has a `source`, which is `popular` when a short item-based list was filled with popular items, and a short `reason` that explains the recommendation without naming anything about the visitor. `maxPerCategory` caps how many items of one category the list holds, and `fallback: 'content'` fills short item-based lists with similar items of the same category first (`source: 'content'`). To compare models on live traffic, pick the model from a feature flag (see [Choosing a model with an experiment](../../README.md#choosing-a-model-with-an-experiment)). Personalized `for_you` lists are not available through `recommend()`: they need a request signed with the project's recommendation secret, so the store's server calls the Recommender directly (see [Personalized recommendations](../../README.md#personalized-recommendations)).

### Feature flags

`loadFlags(personProperties?)` asks the Recommender for the project's enabled flags (`recommendHost` is required) and keeps them in `localStorage`, so later page loads can read the last values before calling it again. `getFlag(key)` returns the variant, `true` or `false`, or `undefined` for an unknown or disabled flag; `isEnabled(key)` is `!!getFlag(key)`.

```js
await rd.loadFlags({ plan: 'pro' })
if (rd.getFlag('new-checkout') === 'test') showNewCheckout()
```

`setPersonProperties(set, setOnce, unset)` sends one `$set` event with `$set` (overwrite), `$set_once` (only when the person does not have the property yet) and `$unset` (a list of names to remove); each part is optional. Person properties passed to `identify()` or `setPersonProperties()` are remembered in `localStorage` and sent with every `loadFlags()` call; properties passed to `loadFlags()` win for the same key and are not remembered. `reset()` forgets them.

`group(type, key, properties?)` stores a group mapping in `localStorage`, attaches `$groups` to every following event, and sends one `$groupidentify` with `$group_set` when properties are given. Caller-supplied `$groups` entries override the stored ones per type. `resetGroups()` stops attaching groups; `reset()` clears them too.

Flags are assigned to the first anonymous id stored in the browser, which `identify()` and `reset()` keep, so a visitor sees the same variant before and after signing in. The first read of each flag value on a page sends `$feature_flag_called` with `$feature_flag` and `$feature_flag_response`; reading it again on the same page sends nothing.

| Option | Default | |
|---|---|---|
| `apiHost` | | Ingestion API URL |
| `recommendHost` | | Recommender URL, needed for `recommend()` and `loadFlags()` |
| `autoPageview` | `true` | `$pageview` on load and on SPA navigation (`pushState`, `popstate`) |
| `flushInterval` | `3000` | Queue flush interval (ms) |
| `batchSize` | `50` | Flush immediately when the queue reaches this size |
| `sessionTimeoutMinutes` | `30` | New `$session_id` after inactivity (at most 24 h per session) |
| `debug` | `false` | Log to the console |

## Behavior

- Identity and session live in `localStorage` (`reapdeep_<key>`), with an in-memory fallback.
- Requests use `Content-Type: text/plain`, so browsers send no CORS preflight.
- 5xx / 408 / 429 / network errors are retried with exponential backoff (up to 30 s), keeping the same `event_id`. Other 4xx responses drop the batch.
- When the tab is hidden or the page unloads, the queue is sent with `sendBeacon` in chunks below 60 KB.
- `identify` sends `$anon_distinct_id` only on an anonymous to identified transition; two identified users are never merged.
- `group` keeps at most one key per group type; a later call for the same type replaces it.
- The queue holds at most 1000 events; the oldest are dropped beyond that.

## Development

```
npm install
npm test
npm run build            # dist/reapdeep.esm.js, dist/reapdeep.min.js, dist/autocapture.js, dist/reapdeep-autocapture.min.js, .d.ts
node demo/serve.mjs      # demo page at http://localhost:5500
.\demo\e2e.ps1           # headless Chrome -> ingestion -> Kafka -> StarRocks
```

### Session replay

Replay is a separate entry point so the main SDK keeps its size budget. It uses the same client, so identity and `$session_id` stay on the SDK path:

```html
<script src="https://cdn.example.com/reapdeep.min.js"></script>
<script src="https://cdn.example.com/reapdeep-replay.min.js"></script>
<script>
  const rd = reapdeep.init('pk_...', { apiHost: 'https://ingest.example.com' })
  const disable = ReapDeepReplay.enable(rd, { sampleRate: 1 })
</script>
```

```js
import { init } from '@reapdeep/js'
import { enableReplay } from '@reapdeep/js/replay'

const rd = init('pk_...', { apiHost: 'https://ingest.example.com' })
const disable = enableReplay(rd, { sampleRate: 1, maskAllText: false })
```

Input values are always masked. Elements with `.rd-no-capture`, `[data-rd-no-capture]` or a custom `blockSelector` are not recorded. Text is masked with `.rd-mask`/`[data-rd-mask]`; set `maskAllText: true` to mask every text node. Canvas, cross-origin iframes and fonts are not recorded.

The recorder buffers events and flushes every 10 seconds or at 512 KB as gzip-compressed NDJSON. Sampling is deterministic per session id. A failed upload is retried once and then dropped. The page must also enable replay in Settings; ingestion drops chunks for disabled or unsampled projects. Recordings are kept for the project retention period and are removed with person and project deletion.
