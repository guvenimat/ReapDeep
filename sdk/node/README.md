# @reapdeep/node

Server-side Node.js client for ReapDeep: event import with a server key and local feature flag evaluation. ESM only, Node.js 20 or later, no runtime dependencies.

It needs a **server key** (`sk_...`). Keep it on the server: it can write events for any person in the project and read every flag's targeting rules. Never use this SDK in a browser; ingestion refuses a server key sent with an `Origin` header.

## Install from source

```bash
cd sdk/node
npm install
npm run build
```

Then install the folder from the consuming project with `npm install /path/to/ReapDeep/sdk/node`.

## Set up

```ts
import { ReapDeep } from '@reapdeep/node'

const client = new ReapDeep({
  serverKey: 'sk_...',
  ingestionUrl: 'http://localhost:8000',
  recommenderUrl: 'http://localhost:8002',
})

client.capture('order_completed', 'customer-42', {
  order_id: '1001',
  amount: 49.9,
  $ip: '203.0.113.7',
})
await client.flush()
await client.shutdown()
```

`capture` only queues. The queue is sent every `flushInterval` (5000 ms) or when `batchSize` (500) events are waiting, through `POST /batch`. Retries use the same body and idempotency key, honour `Retry-After`, back off exponentially, and stop after `maxAttempts` (4). A rejected batch is not retried. When the queue is full, the newest event is dropped and counted in `droppedEvents`.

| Option | Default | |
|---|---|---|
| `ingestionUrl` | `http://localhost:8000` | Ingestion API URL |
| `recommenderUrl` | `http://localhost:8002` | Recommender URL, needed for `loadFlags` |
| `flushInterval` | `5000` | Queue flush interval in milliseconds |
| `batchSize` | `500` | Flush immediately when the queue reaches this size |
| `maxQueueSize` | `10000` | Queue limit; the newest event is dropped beyond it |
| `flagRefreshInterval` | `30000` | Flag definition refresh interval in milliseconds |
| `maxAttempts` | `4` | Delivery attempts per batch |
| `requestTimeout` | `30000` | Timeout per HTTP request in milliseconds |
| `sendFlagExposures` | `true` | Send `$feature_flag_called` on flag reads |
| `onError` | | Receives background send and refresh errors |

Queued events are flushed on normal process exit. Call `shutdown()` on `SIGTERM` or before `process.exit()`, which do not wait for asynchronous work.

The server takes no IP address or user agent from these requests. Pass `$ip` to attribute an event to a visitor's address.

## Events

```ts
client.identify('customer-42', 'browser-id', { plan: 'pro' })
client.setPersonProperties('customer-42', { plan: 'pro' }, { first_order: '1001' }, ['trial_ends'])
client.groupIdentify('customer-42', 'company', 'acme', { plan: 'pro' })
client.capture('order_completed', 'customer-42', {}, undefined, undefined, { company: 'acme' })
```

## Importing history

```ts
const result = await client.importEvents(orders.map((order) => ({
  event: 'order_completed',
  distinctId: order.customerId,
  properties: { order_id: order.id, amount: order.total },
  timestamp: order.completedAt,
  eventId: `order-${order.id}`,
})))

console.log(result.accepted, result.rejected, result.duplicates)
```

`importEvents` sends batches of 5,000. Each batch carries an `Idempotency-Key` made from its content, so running the same import again writes nothing twice; `replayedBatches` counts the responses that came from the server's record. `accepted` includes duplicates; read `duplicates` for the already-sent count.

## Feature flags

```ts
await client.loadFlags()
if (client.isEnabled('new-checkout', 'customer-42', { plan: 'pro' })) {
  showNewCheckout()
}
const variant = client.getFlag('similar-model', 'customer-42')
```

Definitions are downloaded from `GET /flags/definitions` with the server key and refreshed every 30 seconds. Evaluation happens in process with the same hashing and rules as the Recommender and the browser SDK. Cohort conditions cannot be evaluated locally: `in_cohort` is false and `not_in_cohort` is true. `getFlag` and `isEnabled` send one `$feature_flag_called` exposure per (flag, identity, response); `getAllFlags` never sends exposures.

## Limitations

- Cohort conditions are always treated as if the person is outside the cohort.
- Recommendations are not part of this SDK.
- `accepted` in `ImportResult` includes duplicates.
- Server keys must stay on the server; `/batch` rejects requests with an `Origin` header.
