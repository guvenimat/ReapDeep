# ReapDeep Android SDK

Client SDK for Android: events through the public Ingestion API, remote feature flags and public recommendations. Kotlin/JVM core with an optional Android adapter, no runtime dependencies beyond Kotlin stdlib and the platform `org.json`.

## Modules

- `reapdeep-core`: JVM library, Java 8 target, coordinates `com.reapdeep:reapdeep-core:0.1.0`.
- `reapdeep-android`: Android adapter, `ReapDeepAndroid.setup`, minSdk 24.
- `sample`: JVM application used by `deploy/local/mobile-test.ps1`.

The Android module is not part of the default build. Build it with `gradle -p sdk/android :reapdeep-android:build -Preapdeep.android=true` and an Android SDK installed. It is an opt-in module only; environment variables do not enable it. This environment has no Android SDK, so the adapter is **UNVERIFIED**.

## Add from source

```kotlin
include(":reapdeep-core", ":reapdeep-android")
project(":reapdeep-core").projectDir = file("../ReapDeep/sdk/android/reapdeep-core")
project(":reapdeep-android").projectDir = file("../ReapDeep/sdk/android/reapdeep-android")
```

```kotlin
val client = ReapDeepAndroid.setup(
    context,
    "pk_...",
    "https://ingest.example.com",
    ReapDeepOptions(recommenderHost = "https://reco.example.com"),
)
client.capture("checkout_started", mapOf("item_id" to "linen-shirt", "price" to 49))
client.identify("customer-42", mapOf("plan" to "pro"), mapOf("first_seen" to "2026-01-01"))
client.setPersonProperties(set = mapOf("plan" to "pro"), unset = listOf("trial_ends"))
client.group("company", "acme", mapOf("plan" to "pro"))
client.screen("Home", mapOf("tab" to "featured"))
val flags = client.loadFlags(mapOf("plan" to "pro"))
if (client.isEnabled("new-checkout")) { ... }
val items = client.recommend(RecommendOptions(model = "co_viewed", itemId = "linen-shirt", limit = 8))
client.flush()
```

On a plain JVM, add `org.json:json` at runtime because the core declares it as `compileOnly`. Android provides `org.json` itself. `flush()`, `loadFlags()` and `recommend()` block and must not be called on the Android main thread; use `flushAsync()`, `loadFlagsAsync()` and `recommendAsync()` there.

## Behavior and limits

- `$lib` is `reapdeep-android`; `$lib_version` comes from `gradle.properties`.
- Identity and session are persisted in `filesDir/reapdeep/<api-key-hash>`; writes are atomic.
- Sessions expire after 30 minutes of inactivity and never last more than 24 hours.
- `reset()` creates a new anonymous id and session, keeps the queue, clears super properties, groups, person properties and flags, and keeps the first anonymous id used for flag assignment.
- The queue flushes at 20 events or every 30 seconds, sends at most 100 events per request, keeps at most 1000 and drops the oldest event when full.
- 408/429/5xx/network retries keep event ids with exponential backoff from 1 s to 60 s and honor `Retry-After`; other 4xx responses drop the batch. `401` reports `invalid project key`.
- `optOut()` clears the queue and stops queueing or sending; the choice is persisted.
- There is no autocapture, replay or `alias`. `screen()` is a custom `$screen` event and is not part of web analytics.
- The server deduplicates by `event_id` for 600 seconds. A retry after a lost success response can duplicate events if it arrives later than 10 minutes.
- Local HTTP needs an Android network-security cleartext exception; production should use HTTPS.
- No Maven publishing is configured.

## Tests

```bash
gradle -p sdk/android test --no-daemon
```

The JVM core tests run in the Gradle container. The Android adapter is not compiled here.
