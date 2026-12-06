# ReapDeep iOS SDK

Client SDK for iOS and macOS: events through the public Ingestion API, remote feature flags and public recommendations. Swift 5.9 or later, iOS 15 or macOS 12, no dependencies.

## Install from source

Add the package folder as a local Swift package:

```swift
.package(path: "../ReapDeep/sdk/ios")
```

## Usage

```swift
import ReapDeep

let client = ReapDeep(
    apiKey: "pk_...",
    host: "https://ingest.example.com",
    options: ReapDeepOptions(recommenderHost: "https://reco.example.com")
)
client.capture("checkout_started", properties: ["item_id": "linen-shirt", "price": 49])
client.identify("customer-42", setProperties: ["plan": "pro"], setOnceProperties: ["first_seen": "2026-01-01"])
client.setPersonProperties(set: ["plan": "pro"], unset: ["trial_ends"])
client.group("company", "acme", properties: ["plan": "pro"])
client.screen("Home", properties: ["tab": "featured"])
let flags = try await client.loadFlags(properties: ["plan": "pro"])
if client.getFlag("new-checkout") == .variant("test") { ... }
let items = try await client.recommend(model: "co_viewed", itemId: "linen-shirt", limit: 8)
await client.flush()
```

`ReapDeepLifecycle.observe(client)` registers the UIKit background flush; `DeviceInfo.current` fills the device fields from `UIDevice`, `UIScreen` and `Bundle`. The UIKit part is compiled only on Apple platforms and is **UNVERIFIED** in this repository because the machine has no Xcode.

## Behavior and limits

- `$lib` is `reapdeep-ios`; `$lib_version` comes from `VERSION`.
- Identity and session are persisted in `Application Support/ReapDeep/<api-key-hash>`; writes are atomic.
- Sessions expire after 30 minutes of inactivity and never last more than 24 hours.
- `reset()` creates a new anonymous id and session, keeps the queue, clears super properties, groups, person properties and flags, and keeps the first anonymous id used for flag assignment.
- The queue flushes at 20 events or every 30 seconds, sends at most 100 events per request, keeps at most 1000 and drops the oldest event when full.
- 408/429/5xx/network retries keep event ids with exponential backoff from 1 s to 60 s and honor `Retry-After`; other 4xx responses drop the batch. `401` reports `invalid project key`.
- `optOut()` clears the queue and stops queueing or sending; the choice is persisted.
- There is no autocapture, replay or `alias`. `screen()` is a custom `$screen` event and is not part of web analytics.
- The server deduplicates by `event_id` for 600 seconds. A retry after a lost success response can duplicate events if it arrives later than 10 minutes.
- Local HTTP needs an ATS exception; production should use HTTPS.
- No publishing is configured.

## Tests

```bash
swift test
```

The Linux core is tested with the official Swift container. The UIKit adapter and sample are not compiled on Linux.
