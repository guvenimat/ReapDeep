# ReapDeep architecture

This document explains how ReapDeep is built and, more importantly, why. Each section states the
decision, the alternatives that were considered, and the measurement or failure mode that settled it.
The [README](../README.md) covers setup and usage.

## 1. Goals and constraints

| Area | Target | Result (single machine, see section 9) |
|---|---|---|
| Ingestion throughput | 10K events/s sustained, 50K/s peak | 10K and 49,975 events/s |
| Ingestion latency | p99 < 50 ms | 7.0-9.6 ms |
| Durability | an event acknowledged with `202` is never lost | 0 lost of 1.9M |
| Freshness | queryable < 30 s after capture | 3.7-10.6 s |
| Trend query | p95 < 1 s (30 days, project with 100M events/month) | 110 ms totals, ~1.1 s unique users |
| Funnel query | p95 < 3 s (same data) | 4.1 s exact, 0.8-1.2 s sampled |

Other constraints: multi-tenant from day one, permissively licensed code dependencies only (MIT, Apache 2.0,
BSD-2-Clause and the PostgreSQL License; no AGPL or BSL, which rules out MinIO, Redpanda and k6; the dashboard
font, Inter, is SIL OFL 1.1), one regional cell per deployment (a project cannot move between regions), events kept for one year.

## 2. Components

```mermaid
flowchart LR
    SDK["JS SDK"] -->|"POST /capture"| ING["Ingestion API"]
    ING -->|"acks=all"| K[("Kafka: events")]
    ING -. "new names, batched" .-> PG
    K -->|"Routine Load"| SR[("StarRocks")]
    K --> PW["Person worker"]
    PW -->|"one transaction"| PG[("PostgreSQL")]
    PG -->|"outbox"| KU[("Kafka: person updates")]
    KU -->|"Routine Load, merge_condition = version"| SR
    PW -. "deletion job" .-> SR
    QA["Query API"] --> SR
    QA --> PG
    DB["Dashboard"] -->|"/api via nginx"| QA
    PW -. "cohorts, recommendation lists" .-> PG
    RC["Recommender"] -->|"reload on change"| PG
    SDK -->|"GET /recommend, GET /flags"| RC
```

| Component | Responsibility | Why it is separate |
|---|---|---|
| Ingestion API (.NET, Native AOT) | validate, enrich, write to Kafka | the only latency-critical service; stays stateless |
| Kafka | durable buffer between capture and storage | decouples ingestion from StarRocks load and maintenance |
| StarRocks | event, person and mapping tables for analytics | columnar scans plus real joins and upserts |
| PostgreSQL | accounts, projects, keys, persons (source of truth), saved insights | transactional data and row-level locking |
| Person worker (.NET, Native AOT) | identity resolution, outbox publishing, deletion job | keeps identity logic off the ingestion hot path |
| Query API (.NET, Native AOT) | analytics, catalog and management endpoints; auth and tenancy | one place to enforce `project_id` filters |
| Recommender (.NET, Native AOT) | public `GET /recommend` and `GET /flags` with the project's public key | different security model (public key, open CORS) and latency budget; never touches StarRocks |
| Dashboard (React, nginx) | UI; same origin as the API | no CORS needed, cookie sessions work |

All four .NET services are Minimal API or Worker projects, and compile to Native AOT (about 30-60 MB
of memory each). JSON uses System.Text.Json source generation throughout.

### Code structure

Each service is organized by feature, not by technical layer, and keeps three kinds of classes apart:

| Kind | Examples | Rule |
|---|---|---|
| Endpoints | `MemberEndpoints`, `AnalyticsEndpoints` | map routes, declare access (`.RequireUser()`, `.RequireManager()`), translate results to HTTP; no SQL |
| Services and pure logic | `TrendService`, `MembershipRules`, `EventTimestamps`, `IdentityEvent` | validation and business rules; unit tested without a database |
| Data access | `MemberRepository`, `PersonTransaction`, `StarRocksClient` | one class per store and aggregate; return typed records |

There is deliberately no mediator, no repository interfaces and no generic layers: with one
implementation per abstraction they would only add indirection. Cross-cutting concerns live in one
place each: tenancy in `ProjectAccessMiddleware`, errors in `ApiExceptionHandler` (validation -> 400,
StarRocks resource limits -> 503), and composition in each service's `HostingExtensions`. Tenancy is a
middleware rather than an endpoint filter on purpose: Minimal API binds handler parameters before
filters run, so the project must be resolved earlier for `ProjectContext` to bind as a parameter. Routes
opt in through group metadata (`RequireProjectAccess()`), and per-route role checks are declared next to
the route (`RequireUser()`, `RequireManager()`).

The dashboard follows the same idea: `app/` (shell, routing, theme), `api/` (typed client and
contracts), `components/` (UI primitives, query editors, and the SVG charts), `features/<name>/` (one
folder per screen), `lib/` (hooks and formatting) and `styles/` (design tokens first, then base,
layout, components and charts). There is no UI or chart library; the only runtime dependency besides
React is the self-hosted Inter font, so no request leaves the deployment for fonts or assets.

**Data access choice.** PostgreSQL access uses Dapper with **Dapper.AOT**, which replaces Dapper's
reflection with build-time interceptors so it works under Native AOT. Its analyzer rejects call shapes it
cannot intercept (for example `CommandDefinition`), but it skips row types that are `private` without
any diagnostic, so a unit test enforces that every `*Record` row type is non-private. StarRocks queries
do not use Dapper: their SQL and parameter lists are generated at run time by `SqlBuilder`, so a small
`StarRocksClient` with typed row mappers is simpler and keeps cancellation support for long queries.

### Data regions

**Control plane is global, data plane is regional.** Users, organizations, memberships, projects,
API keys and settings live in the shared PostgreSQL (the global control plane). Event ingestion,
Kafka, StarRocks, the replay object store, the recommender and analytics queries form a regional
cell. This repository runs one cell, and its region is configuration (`Region:Current`, `eu`
locally). The `us` hosts in the sample configuration are fake `.test` domains; a second cell is not
run locally. Each project gets a `data_region` (`eu` or `us`) at creation and it never changes (a
database trigger rejects updates); `CreateProjectRequest.data_region` defaults to the current cell.

**Misdirected requests.** No service forwards or proxies across regions. When a request resolves a
project whose region is not the cell's region, the service answers `421 Misdirected Request` and
names the correct host: the Query API returns
`{"error":{"code":"project.wrong_region","message":"..."},"region":"us","dashboard_url":"...","ingest_url":"..."}`;
ingestion returns the existing error fields plus `region` and `ingest_url`; the recommender returns
`region` and `recommender_url`. A client that was given the wrong host learns where to go instead of
writing data into the wrong cell, and the dashboard shows the regional link instead of a generic
error. Control-plane endpoints (`GET /project`, `DELETE /project`, `POST /projects`, `GET /members`)
are exempt so a client can inspect, create and delete projects across regions.

**Limits.** There is no data movement between regions and no cross-region query: a project's data
lives in one cell forever. Persons, identity mappings and group tables also live in the shared
PostgreSQL in this demo; a real deployment would keep them in the regional cell, so the person
worker only sees its cell's projects. Here a project in the other region simply has no event data in
this cell.

## 3. Ingestion

**Request path.** `POST /capture` accepts a batch of up to 1,000 events. Content-Type is ignored so
`navigator.sendBeacon` works. Each event gets:

- a server-assigned UUIDv7 `event_id` when the client did not send one;
- a corrected timestamp: the client clock skew is measured from `sent_at`, future timestamps (more than
  one hour) fall back to server time, and events older than 364 days are rejected;
- user agent parsing into browser, OS and device type;
- GeoIP country lookup (DB-IP Lite) into `$country_code`, before the client IP is anonymized;
- promotion of common properties (`$current_url`, `$pathname`, `utm_*`, screen size, ...) to their own
  columns, removing them from the JSON blob. A value that does not fit its column (an object, an
  array, or a non-integer screen size) stays in the JSON blob instead of being dropped;
- the client IP, with the last octet of IPv4 and everything after the first 48 bits of IPv6 zeroed
  when the project anonymizes IP addresses (the default).

**Per-project quota.** Before anything is claimed or written, the batch reserves its events in a
per-project, per-second counter in Redis (an atomic Lua script that only counts accepted events).
The limit is `projects.ingest_events_per_second` or, when that is empty, `Ingestion__EventsPerSecondPerProject`
(2,000 by default); `0` means unlimited and other values are at least 1,000 so the largest batch always
fits. A batch over the limit gets `429` with `Retry-After: 1`, which the SDK retries. Without Redis
the quota is not enforced.

**The 202 guarantee.** The response waits until Kafka has acknowledged every event in the batch,
independently of the client connection, so a client that disconnects never leaves a half-handled batch.
The producer uses `acks=all`, idempotence, `linger.ms=5` and LZ4. Micro-batching across concurrent
requests is what keeps p99 low despite `acks=all`. If Kafka does not acknowledge within 10 s, the
client gets `503`, the dedup claims of the events Kafka did not acknowledge are released, and the SDK
retries with the same `event_id`, so a retry neither loses nor duplicates events.

**Message key.** Each message is keyed by `{project_id}:{distinct_id}`, so all events of one distinct
ID land on the same partition and are consumed in the order they were accepted. The person worker
relies on this: two `$set` events for the same ID are applied in order even after a backlog. Without a
key, a restarted worker read the partitions in a different order and kept the older value for about
40% of the IDs in a test with 40 pairs.

**Native AOT.** Confluent.Kafka sets up its native delegates through reflection, which the trimmer
removes. The project roots the assembly (`TrimmerRootAssembly`); without it the service builds but
fails at the first produce call.

**Definitions without a hot-path cost.** The event and property dictionary that powers autocomplete
is maintained by the ingestion API itself. It keeps an in-memory set of `(project, scope, name)` it has
seen, and only names that are new (or not refreshed for an hour) are queued. A background task writes
the queue to PostgreSQL every 10 s with one `unnest` upsert, and infers a type for each property
(string, number, boolean, datetime). A request never waits on PostgreSQL; the cost on the request path
is one dictionary lookup per property. Names are recorded only after Kafka acknowledges the batch, and
each project is capped at 10K names per scope so clients that put IDs into property names cannot
exhaust memory. The load test showed no change in p99.

**Client IP.** `X-Forwarded-For` is honored only from networks listed in
`ForwardedHeaders:TrustedNetworks`. ASP.NET Core treats an empty trusted list as "trust everyone",
so the middleware is not registered at all when the list is empty.

## 4. Storage

### Why StarRocks

ClickHouse was the obvious alternative. The deciding requirement was persons: identity merges change
which person an anonymous distinct ID belongs to, and person properties change over time. StarRocks
offers Primary Key tables with real upserts (and a `merge_condition` for ordering) plus a cost-based
optimizer with colocated joins. In ClickHouse the same model needs ReplacingMergeTree with `FINAL` or
argMax rewrites and dictionary tricks for the join. StarRocks also ingests directly from Kafka with
Routine Load, so no separate consumer service is needed.

### Tables

| Table | Model | Sort key | Distribution |
|---|---|---|---|
| `events` | Duplicate Key (append only) | `project_id, event, timestamp` | `HASH(project_id, distinct_id)`, colocate group `events_pdi` |
| `person_distinct_ids` | Primary Key | `project_id, distinct_id` | same hash, same colocate group |
| `persons` | Primary Key | `project_id, person_id` | `HASH(project_id, person_id)` |
| `groups` | Primary Key | `project_id, group_type, group_key` | `HASH(project_id, group_type, group_key)` |

- **Multi-tenancy:** shared tables, `project_id` first in every key. No table per customer.
- **Partitioning:** `events` is partitioned by day with `partition_live_number = 365`, so the one-year
  retention is a partition drop, not a delete.
- **Distribution key:** hashing by `project_id` alone was the first design. It puts a large project's
  day into a single bucket: data skew and a single scan thread, which would make the trend target
  impossible. Hashing by `(project_id, distinct_id)` spreads a project over every bucket, and because
  `person_distinct_ids` uses the same key and bucket count in the same colocate group, the person join
  runs locally on each node without a shuffle. `persons` is joined by `person_id`, so colocating it
  would not help.
- **Properties:** frequent properties are real columns; the rest stay in a `properties` JSON column with
  StarRocks flat JSON enabled. Storage measured 27.3 bytes per event with ZSTD.
- **Bucket count:** 8 locally. For production, 32 was chosen from the measured row size: 10K events/s
  is about 23 GB per daily partition, which is ~0.7 GB per tablet with 32 buckets (StarRocks recommends
  1-10 GB) and fills the scan parallelism of a 3 x 16-core cluster. The bucket count of a colocate group
  cannot change later, so the choice leaves room to grow.

**Data retention** is per project: `projects.retention_days` is `30`, `90`, `180` or `365` (the default),
checked by the database and exposed in Settings to owners. For a project below 365 days, the person
worker deletes `analytics.events` rows with `timestamp < floor` and `analytics.cohort_members_history`
rows with `snapshot_day < floor`, where `floor` is `(UTC today) - retention_days` as a date; the run is
recorded in `project_retention_runs` so it happens once a day. Nothing else is deleted: persons,
identity and groups are state, replay already has a 30-day policy and alert history stays in PostgreSQL.
Projects at 365 days are left to the partition TTL. StarRocks `DELETE` rewrites the affected day
partitions, so the job deletes at most once per project per day and lets compaction catch up. Ingestion
rejects analytics events older than `min(364 days, retention_days)` with the same counts as the global
age limit. Query ranges are not clamped; a range before the floor simply returns no data. The delete is
idempotent, so several person-worker replicas can run the job without a lease; they may repeat the same
`DELETE` but cannot corrupt it.

## 5. Identity resolution

The SDK sends `$identify` with the new user ID as `distinct_id` and the previous anonymous ID in
`$anon_distinct_id`, and `$set` for property updates. Any event may also carry `$set_once`
(properties to set only when missing) and `$unset` (a list of names to remove). The person worker
consumes the events topic and only processes `$identify` and events that carry one of these.

**PostgreSQL is the source of truth** for persons and mappings. Identity events are micro-batched:
the consumer collects up to `Identity:BatchMaxMessages` (1000) messages for at most
`Identity:BatchMaxWaitMilliseconds` (50 ms) and applies the consecutive identity events of that
batch in one transaction with advisory locks on the involved distinct IDs, still in event order and
with the same per-event SQL as a single event. A `$groupidentify` or an unparsable message ends the
shared transaction and is handled through the single-message path; messages without identity work
are skipped without splitting the batch. If the shared transaction fails (a deadlock, a timeout or
a non-transient error) it is rolled back and its identity events are retried one by one through the
single-event path with the usual retry and dead-letter rules. Kafka offsets are stored only after
the whole batch is committed or handled, so a crash replays the batch; the writes are idempotent.
The rules:

| `$identify(user, anon)` | Result |
|---|---|
| neither known | create an identified person, link both IDs |
| user known, anon new | link anon to the user's person |
| user new, anon's person anonymous | the user takes over that person |
| user new, anon's person already identified | create a new person for the user; do not move anon |
| both on the same person | apply `$set` only |
| different persons, anon's is anonymous | merge: move all of anon's IDs, properties `P_anon || P_user`, then apply `$set` |
| different persons, both identified | reject the merge |

Two identified persons are never merged; that is how shared devices stay correct.

**Properties follow event time, not processing order.** The Kafka key keeps the events of one
distinct ID in order, but an anonymous ID and the user it merges into have different keys, so after a
backlog the worker can see the user's `$identify` before an older anonymous `$set`. Applied in
processing order, the older value won for 16 of 30 visitors in a test. Each person therefore stores
the event time of every property in `property_times` (microseconds), and the SQL functions
`person_props_set`, `person_times_set` and `person_times_merge` only let a value
replace another one with an older or equal time. A merge keeps the identified person's value where
both have one, with its time, and takes the anonymous person's other properties with theirs. A late
event still adds properties the person does not have yet.

`$set_once` and `$unset` use the same times (migration 0009, `person_props_apply` /
`person_times_apply`). Within one event the order is `$set_once`, `$set`, `$unset`. A value written by
`$set_once` stores its time negated: any `$set` replaces it, and an earlier `$set_once` that arrives
late replaces it too, so the first one wins whatever the processing order. `$unset` removes a
property whose time is not newer and leaves its time as a tombstone, so an older `$set` or
`$set_once` arriving later does not bring it back while a newer one does. In a merge the identified
person's tombstones also drop the anonymous person's value for that property. Properties written before this change
have no time and lose to any timed value. A person's `created_at` is the time of its first identity
event, so backfilled data gets its real date.

**Transactional outbox.** The naive "write PostgreSQL, then publish to Kafka" loses updates if the
process dies between the two steps: on replay the state has already changed, so no update is produced
again. Instead, changed rows are written to `person_outbox` in the same transaction, and a separate
loop publishes and deletes them. StarRocks applies them with `merge_condition = version`, so an older
message can never overwrite a newer row even if delivery order varies.

**Groups.** Events can carry `$groups`, a small JSON object of active group types and keys. The snapshot belongs to the event, so no events schema or routine load changes. A `$groupidentify` event writes group properties to PostgreSQL (`groups`, keyed by project, type and key, with per-property times); a background writer mirrors changed rows to the `analytics.groups` StarRocks table and a sweep retries rows whose `synced_at` is older than `updated_at`. Deletion uses a `group_deletions` queue because the Query API has no DELETE grant on StarRocks. Group-property filters join `analytics.groups` by the event-time key; the join is not colocated with `events` (groups are much smaller). Trends can count `unique_groups`; funnels can use the group key as their actor; other analyses reject group options.

**No person ID on events.** Events are never rewritten after a merge. Queries resolve the person at
read time with `COALESCE(pdi.person_id, e.distinct_id)` over a `LEFT JOIN`. An early proposal created a
person for every distinct ID and used an `INNER JOIN`; that would have made the worker process every
event, created rows for every bot and anonymous visitor, and made events disappear from queries whenever
the worker lagged. The `LEFT JOIN` gives the same answers without those costs, and it is still colocated.

**Re-created mappings.** New mappings start at a time-based version (microseconds since the epoch),
not 1. Without this, a deleted and later re-created distinct ID would be ignored by StarRocks, because
its deletion tombstone has a higher version than the new row.

## 6. Query layer

**One SQL builder.** Every StarRocks analytics statement is produced in the shared `ReapDeep.Analytics`
library by `SqlBuilder` (and `CohortSql`, which uses its parameters and conditions). The builder's
constructor takes the project ID and a UTC time range and adds both filters; there is no code path that
builds a query without them, and every cohort statement filters by project as well. Values are always parameters, JSON paths are parameters too, and property names are
validated against a strict pattern before they reach SQL.

**Time zones without losing partition pruning.** Projects have a time zone, but `WHERE` clauses use UTC
boundaries computed in C#. A `convert_tz` in the filter would disable partition pruning. The time zone
is only applied when grouping into buckets, and when the range has no DST change the builder uses a
fixed `seconds_add` offset instead of `convert_tz` (about 400 ms faster on 50M rows).

**Optimizations found by the benchmark** (results identical before and after):

| Change | Why | Effect |
|---|---|---|
| Unique users: aggregate to `(distinct_id, bucket)` first, then join persons | the join ran on 50M rows; after the pre-aggregation it runs on ~6M | 2.4 s -> 1.1 s |
| Buckets and period total as two parallel queries instead of `GROUPING SETS` | the grouping-sets plan was slower than two scans | trend 626 -> 110 ms |
| Dedup with `COUNT(DISTINCT xx_hash3_64(event_id))` | distinct on strings exceeded the 13 GB memory limit | HTTP 500 -> 1.4 s |
| Funnel person key as a 64-bit hash, optional deterministic sampling | `window_funnel` itself is the bottleneck (3.7 s even without the join) | exact 4.1 s, 10% sample 0.8 s |

Tried and rejected: higher `pipeline_dop` (slower), a single CTE scan for buckets and totals (not
faster), second-level deduplication before `window_funnel` (no fewer rows).

**Sampling is explicit.** Funnel sampling selects persons by hash, scales the counts, reports the
sampling rate in the response, and the UI labels sampled results. Exact is the default; the choice
between accuracy and speed belongs to the user.

**Funnel times and drop-offs.** Time to convert is a second query next to `window_funnel`, which only
returns the level reached: per person it takes the first step-1 timestamp and, for each later step, the
earliest matching timestamp inside the window (`array_agg` per step, then `array_min(array_filter(...))`
layer by layer); it reports the median and average per step. Each layer ends with a no-op
`WHERE t1 IS NOT NULL ... LIMIT 9223372036854775807`: without it the StarRocks 4.0 optimizer merges the
lambda projections into the aggregation and rejects its own plan ("Input dependency cols check failed").
The drop-off list runs `window_funnel` on the raw person key (no hash, no sampling) and returns the persons
at exactly level k (dropped) or at least k (converted); the dashboard can save up to 10,000 of them as a
static cohort.

**Retention** forms cohorts from each person's first start event in the range (daily or weekly, in the
project time zone), then counts distinct persons who did the return event in each later period. Periods
that have not happened yet are returned as `null`, so "nobody came back" and "not yet" are different.

**Paths** take each person's first start event, the events that follow within a window, collapse
consecutive repeats with `LAG`, number them with `ROW_NUMBER`, and aggregate both per step and per full
path (`group_concat` with a control-character separator).

**PostgreSQL for person lookups.** Person lists and profiles are read from PostgreSQL, where
`person_id` is indexed; in StarRocks `person_distinct_ids` is distributed by `distinct_id`, so a lookup
by `person_id` would scan every bucket. For a person's event history, the person's distinct IDs come
from PostgreSQL and become an `IN` list on `events.distinct_id`, which prunes buckets (8 of 8 tablets
scanned before, 2 of 8 after).

**Duplicates** from SDK retries are rare. Exact deduplication is 13x slower, so it is an option per
query rather than the default. Unique users and funnels are unaffected by duplicates anyway.

### Cohorts

A cohort is either a rule set (OR'ed groups of AND'ed conditions: performed an event N times in the
last D days, did not perform an event, person property) or a static list of IDs. A funnel condition can
also filter the events of each step by event properties only. The design choices:

| Decision | Alternative | Why |
|---|---|---|
| Materialize membership into `cohort_members` | expand the rules into every analysis | a rule scans up to 90 days of events; doing that inside every trend and funnel would double their cost. Materialized, the analysis pays only a join. The live preview in the editor still evaluates the rules on the fly. |
| Key membership by `(project_id, distinct_id)` in the `events_pdi` colocate group | key by person | the cohort filter becomes a bucket-local `LEFT SEMI JOIN` on `events` (verified with EXPLAIN) and does not need the person mapping; the `COALESCE(pdi.person_id, e.distinct_id)` rule is untouched. A person is expanded to all of their distinct IDs when the cohort is calculated. |
| Count per distinct ID first, then `LEFT JOIN` the mapping and sum per person | join first | the same pre-aggregation that made unique users fast; anonymous events still count for the merged person, and "did not do Y" is checked across all of the person's IDs. |
| Calculate in the person worker | in the Query API | the Query API's StarRocks user can only `SELECT`. The rule compiler lives in the shared `ReapDeep.Analytics` library so both services use the same SQL. |
| Versioned writes with a 60 s grace period | overwrite in place | a refresh writes a new version and switches `active_version` in PostgreSQL in one transaction; queries already running finish on the old version, which is dropped once it has been retired for 60 s. |
| Shared/exclusive per-project advisory lock between refreshes and deletion batches | none | without it a refresh that read the static list before a deletion committed could write the deleted IDs back afterwards (found by `deletion-test.ps1`). |
| A daily snapshot in `cohort_members_history`; a filter can set `as_of` | keep every version, or evaluate the rules at query time | old versions are purged after 60 s. A daily snapshot is small (one row per member and day) and lets an analysis use membership on a fixed past day. This is not per-bucket membership: a missing snapshot day matches nobody. |
| Refuse to delete a cohort while a flag condition references it | delete and leave the flag targeting an empty cohort | a deleted cohort would silently turn an `in_cohort` condition into "nobody"; the `409` names the flags so the manager can remove the condition first. |

Semantics: analyses use current membership unless a cohort filter sets `as_of`. Refreshes run hourly by default (every 30 s in the local
compose file), at most two at a time, and the jobs' StarRocks user is in its own resource group with a
CPU weight of 2 so calculations do not starve interactive queries. Behavioral windows are capped at
90 days, because each refresh scans that much data; longer windows would need a daily per-person
summary table.

### Recommendations

| Decision | Alternative | Why |
|---|---|---|
| `item_id` as its own `events` column | read `properties.item_id` from JSON | the person x item aggregation and self-join run on it; a column compresses better and keeps the SQL simple (measured in section 9) |
| One `purchase` event per item, linked by `order_id` | an `items` array inside one event | exploding JSON arrays in SQL is slow and brittle; `trackPurchase` in the SDK hides the difference |
| Models computed in the person worker, lists stored in PostgreSQL | compute per request | a model scans 30-90 days; the serving path has a single-digit-millisecond budget |
| Lists hold only `item_id` and `score`; catalog fields are joined at request time | store titles and stock in the lists | a product that goes out of stock disappears immediately instead of at the next refresh |
| Separate public Recommender service | an endpoint in the Query API | public key and open CORS instead of secret keys and sessions; it reads only PostgreSQL and keeps everything in memory |
| Cosine similarity over each person's 50 most recent items, with 5 added to the denominator | raw co-occurrence over full histories; plain cosine | raw counts favor popular items; the cap bounds the self-join, which grows with the square of a person's item count (bots, crawlers); without the added constant two items seen by the same two people and nobody else score 1.0 and outrank well-supported neighbours |
| Hit rate against a popular baseline, on demand | offline evaluation in a notebook | it runs as one read-only StarRocks query from the Query API, so anyone can check a model on their own data |

`catalog_write` API keys (`ck_...`) exist so a store backend can sync products without being able to read
analytics: the project-access middleware rejects them on every endpoint not marked as a catalog endpoint.

The recommendation tables are aggregates over many people and hold no personal data; when a person is
deleted, their interactions drop out at the next refresh.

Personalized recommendations (`for_you`) are the exception, and they are built around it:

| Decision | Alternative | Why |
|---|---|---|
| Store each person's recent items (`person_item_history`) and score at request time | store a finished list per person | the item lists and stock are already live in the Recommender, so a personal list follows stock changes at once; the stored history is small (30 items plus purchases) |
| Request signed with a per-project secret, `HMAC(secret, distinct_id.expires)`, at most one hour | the public key alone | anyone who knows or guesses a `distinct_id` could otherwise read what that person looked at |
| A signature, not a secret API key | a server-only `recommend` key | the same request works from a browser when the store's backend renders the signature into the page |
| The Recommender reads one PostgreSQL row per request | keep every history in memory | the history can be large; the lookup resolves `distinct_id` to the person and is a primary-key read (1.2 ms p50 end to end on the demo project) |
| A deletion request deletes the person's history in the same transaction | wait for the next refresh | the history is personal data |

### Feature flags

| Decision | Alternative | Why |
|---|---|---|
| Evaluate in the Recommender, from an in-memory copy of the enabled flags | an endpoint in the Query API; Redis or PostgreSQL per request | it already serves the public key with open CORS from memory; flags are read on page load and need the same latency budget |
| Reload all enabled flags when `count(*)` or `max(updated_at)` of `feature_flags` changes, checked every 5 s | per-project versions, or LISTEN/NOTIFY | the table is small (at most 200 flags per project); one cheap query covers inserts, updates and deletes |
| Assignment by hashing key, salt and identity into 10,000 buckets; nothing stored | store each assignment | stateless and reproducible; raising the rollout keeps existing visitors in; an assignment table would grow with every visitor |
| Separate hashes for the rollout and the variant | one bucket for both | changing the rollout does not move anyone between variants |
| Identity is the SDK's first anonymous id | the current `distinct_id` | the variant does not change when a visitor signs in, which experiments need; cross-device consistency is given up |
| Person properties come from the request | look up the person in PostgreSQL, or keep every person's properties in memory | no database read per request and no cache that grows with the number of persons; the identity is anonymous, so it often has no stored person yet; client-side flags are not a security boundary anyway |
| Exposure as an ordinary event with `$feature_flag` and `$feature_flag_response` in `properties` | dedicated columns | no schema or Routine Load change; experiment queries can move them to columns later if JSON extraction turns out to be slow |

### Experiments

Every metric can filter its goal events by event properties only; exposure events are never filtered.

| Decision | Alternative | Why |
|---|---|---|
| One StarRocks query per result: exposures and goal events in one scan, first exposure per person, goal events joined after it | pre-aggregated exposure tables | no new tables or jobs; exposure and goal share the same person resolution (`LEFT JOIN person_distinct_ids`) and the same tenant and time filter from `SqlBuilder` |
| Persons with more than one variant are excluded and counted | assign them to their first variant | their outcome cannot be attributed to one variant; the count makes a broken integration visible |
| Default: pooled two-proportion z-test, Welch's t-test, delta-method interval for the relative lift; optional sequential mSPRT and Holm/Benjamini-Hochberg correction; Bayesian posteriors shown alongside | only fixed-horizon frequentist tests | the default stays simple, well known and checkable against reference values; an experiment can opt into always-valid sequential p-values and a confidence sequence, and into a correction across its primary variants and secondary comparisons |
| Distribution functions written in C# (Lanczos log-gamma, incomplete gamma and beta by continued fractions) | a statistics package | no dependency for four functions; unit tests compare them with scipy to 1e-9 relative |
| Variants and percentages are locked while an experiment runs; rollout, targeting and on/off are not | lock the whole flag | rollout and variant use separate hashes, so changing who is in the rollout never moves anyone between variants; turning a broken feature off must stay possible |
| Up to three secondary metrics, each its own StarRocks query and comparison | one combined query | each metric needs its own event scan and test; three keep a request within the gate of four parallel queries |
| Analysis is stored per experiment: `fixed`/`sequential`, `none`/`holm`/`bh`, and the minimum effect for the sequential test; defaults are fixed and no correction | project-wide settings or no choice | results can be read differently without changing the goal; the setting is part of the cached result key |
| Bayesian results are deterministic: beta-binomial posteriors for conversion/funnel, normal posteriors for revenue, Simpson integration for probability-to-be-best, and a normal approximation for credible intervals | Monte Carlo sampling | no RNG in production, stable cache keys and testable reference values; the integration grid is restricted to the posterior mass |
| Sample size from the two-proportion formula in C# (binary search on the normal CDF for the quantiles) | a package or an online calculator | the same distributions as the result pages and no extra dependency; unit tests check the reference values |

### Web analytics

| Decision | Alternative | Why |
|---|---|---|
| Sessions are grouped at query time from the SDK's `session_id` column; a session needs one pageview | a sessions table maintained by a job | no new table, job or Routine Load; the column is already in `events` with a bloom filter, and the demo loads in 70-90 ms for 7-30 days. A sessions table becomes worth it if long ranges on large projects get slow |
| Entry page, source and device come from the session's first pageview (`min_by(x, IF(pv = 1, ts, NULL))`) | the first event, or every event | internal pages carry the site itself as referrer and SDK events can precede the first pageview; StarRocks' `min_by` skips rows whose key is NULL, so the condition picks the first pageview in the same pass |
| Four queries per load (overview of both periods, time series, top pages, session breakdowns as one `UNION ALL` over a shared session CTE) | one query per table and tab (11) | stays under the per-request limit of 4 parallel queries, so one page load never waits for its own queries in the StarRocks queue |
| The previous period is read in the same scan as the current one and split by the session's start | a second set of queries | one query instead of two; a session counts in the period in which it started |
| Country is stored as `$country_code` in the `events.properties` JSON, not as a column | a new `events` column with a Routine Load change | no schema or Routine Load change; flat JSON already keeps frequent keys cheap, and country is low cardinality and only read in breakdowns and filters |

### Heatmaps

Autocapture is an optional SDK entry point that uses only the main client's `capture()`, so identity,
`$session_id`, super properties and batching stay on the SDK path. It sends `$autocapture` for clicks,
form submits and changes, and `$rageclick` for a click burst. The project switch lives in
`projects.autocapture_enabled`; ingestion loads it with the other project settings every 30 seconds and
drops `$autocapture`/`$rageclick` before quota reservation when it is off.

Heatmap SQL lives in `HeatmapSql` and uses three statements: binned points with a metadata row for
`max_y`/`total_clicks`, the top selectors with distinct visitors, and the top pages with their host.
Points use `$click_x_ratio` (50 x-bins) and `$click_y` (20 px y-bins below 20,000 px). The Query API
caches the result for 45 seconds and applies the normal project quota and four-query gate. The dashboard
draws a bin-resolution canvas over an iframe; the iframe uses `sandbox="allow-scripts"` and the CSP
allows outbound HTTPS/localhost frames. Selector-based actions stay out of scope; use a trends filter
on `$el_selector`.

### RFM and lifecycle

RFM scores every person who bought in a 90, 180 or 365-day window on recency (time since the last
purchase), frequency (distinct orders) and monetary value (sum of `amount`, minus `refund` events of the same orders), and maps the recency and
frequency scores to the 11 standard segments (Champions ... Lost). Lifecycle labels each person in each
period as new, returning, resurrecting or dormant.

| Decision | Alternative | Why |
|---|---|---|
| Scores from `RANK()` percentiles: `1 + floor(5 * (rank - 1) / n)` | `NTILE(5)`, or `CUME_DIST()` | most customers have exactly one order. `NTILE` splits equal values across scores, and `CUME_DIST` gives the tied lowest value a high score (one order at 70% cumulative share = score 4). Rank-based percentiles give ties the same score and give the lowest value score 1. |
| Recency ranked on the last purchase timestamp | rank on days in the project time zone | no time zone dependency, so the report and the cohort job score identically; days are only shown |
| Orders = `COUNT(DISTINCT COALESCE(order_id, event_id))` | count purchase events | a purchase event is one item; orders without `order_id` still count, one per event |
| Segments from R and F; M is reported per segment | an R x F x M cube | the standard 11-segment map is a 5x5 R-F grid; M stays visible as average value and revenue share |
| Computed at query time; segments are stored only when saved as a cohort | a nightly `person_rfm` table | always fresh, nothing extra to delete; the purchase scan is narrow because `events` is sorted by `(project_id, event, timestamp)` |
| `rfm_segment` cohort condition, calculated by the existing cohort job | a separate segment store | segment membership gets filters, breakdowns, versioning and deletion for free |
| Lifecycle "new" = not seen in the last N days (default 90, up to 365) | first event ever | "any event" over a full year is a scan of every event of the project; the look-back is shown in the UI |

Project-managed exchange rates are passed into the RFM and experiment-revenue SQL as parameters instead of being stored in a StarRocks table. The list is small (at most 50 currencies), has no history, and must be fresh as soon as it is saved, so a query-time `CASE` expression avoids a Kafka topic, a routine load and another store to keep in sync. The base currency and rates live in PostgreSQL (`projects.base_currency`, `currency_rates`), and the Query API includes them in the result-cache key so a rate change is not served from an old entry.

Both queries aggregate per `distinct_id` first and then merge persons with the `LEFT JOIN` on
`person_distinct_ids`, so purchases made before signing in count for the signed-in person. Lifecycle
uses `LAG`/`LEAD` over each person's distinct active periods; a period is "dormant" for people who were
active in the previous one and not in this one. Scores are relative to the population: a filter or a
cohort filter re-ranks only the matching customers, while an `rfm_segment` cohort always scores all
customers of the project.

Segment movement scores all customers twice with the same window, ending now and N days ago, and joins
the two sets with a `FULL OUTER JOIN` on the person key, so people who became or stopped being customers
appear as "none" on one side. A person's own RFM uses the same project-wide scoring filtered to one
person key, which keeps the profile, the cohorts and the movement view consistent.

### Alerts

| Decision | Alternative | Why |
|---|---|---|
| Alerts watch a saved trend, a funnel's overall conversion, or one RFM segment | a separate metric definition | one query language and one alert editor; the insight already stores filters, cohorts, formulas and the funnel steps. A stored metric string selects the funnel/RFM value. |
| Evaluated by a hosted job in the Query API | the person worker | evaluation reuses `TrendService` and the read-only StarRocks user; claims use `FOR UPDATE SKIP LOCKED` with a 5-minute lease, so several API instances do not evaluate the same alert |
| Notify on transitions only (fired, resolved, error) | notify on every check | a threshold that stays crossed would otherwise send a webhook every 10 minutes |
| Webhooks signed with a per-alert HMAC-SHA256 secret | no signature | receivers can reject forged calls |
| Private, loopback, link-local and metadata addresses refused, checked again in `ConnectCallback` | allow any URL | webhook URLs are user input; without this an admin could make the server call internal services (SSRF). Checking the address the socket actually connects to defeats DNS rebinding |

Only owners and admins can create alerts, because a webhook sends project numbers to a URL outside
ReapDeep. Rule changes keep the current state and schedule an immediate check, so raising a threshold
above the current value produces a "resolved" notification instead of silently resetting. A funnel
alert reports the last step divided by the first as a percentage over the alert window; an RFM alert
reports the selected segment's customers or revenue, is checked daily and only supports above/below.
The in-app bell also receives a "results are ready" entry when an experiment stops. Its notification
preferences are stored per user, project and kind; muted kinds are filtered out of the list and the
unread count, while the underlying events stay in the table.

### Destinations

A destination is a per-project outbound integration. Streaming destinations (`webhook` and `kafka`) use one consumer group per destination on the `events` topic and commit the source offset only after the batch was delivered, giving at-least-once delivery. A new destination starts from events ingested after its creation; it does not backfill. The consumer filters by `project_id` and the optional event-name list and commits skipped offsets; it does not copy the person worker's identity filter. Webhook batches are bounded by event count, bytes and time. A deterministic delivery id (destination id, partition and first source offset) and the event id let receivers deduplicate. Permanent errors or an hour of transient failures move the destination to `failing` and stop it; there is no dead-letter table, so a poison event blocks that destination until the operator fixes the receiver or recreates it. Paused and failing destinations keep their committed offsets.

S3 destinations export one UTC day at a time from StarRocks, not Kafka. The job writes gzip NDJSON to a temporary file, uploads it with the customer's credentials and records the result in `destination_exports`; the lease and next-attempt columns let a crashed worker reclaim a stale `running` row. The file is `{prefix}/project={project_id}/date=YYYY-MM-DD/events.ndjson.gz`; Parquet.Net was rejected because its AOT build produced `IL3053`/`IL2104` warnings. The customer bucket is never created by ReapDeep. Secret values are stored as AES-GCM ciphertext with a versioned key id and are only decrypted in the API and worker; responses expose presence flags, not values. Kafka credentials are mapped separately from the platform `KafkaSettings` because customer certificates are PEM text (`ssl.ca.pem`), not a local file path. The Kafka test action queues a request and the person worker performs it, keeping Confluent.Kafka out of the Query API AOT build. ClickHouse and BigQuery are batch destinations with the same day planner and export lease. Each writes `{table_prefix}events` and `{table_prefix}persons`. ClickHouse uses HTTP `INSERT ... FORMAT JSONEachRow` into a staging table and replaces the `(project_id, day)` events partition or the `project_id` persons partition. BigQuery uses a multipart `jobs.insert` load with truncate into a staging table, then delete and insert query jobs; the emulator ignores partition decorators and clustering. Persons come from PostgreSQL with their `distinct_ids`; a snapshot runs after the first successful day export, every 24 hours, and after every manual export. ReapDeep creates tables, never the ClickHouse database or BigQuery dataset. Person deletion and project deletion clean ReapDeep's copy only; data already delivered is the customer's responsibility, and events already in Kafka can still be delivered until retention expires.

## 7. Authentication and tenancy

- **API keys** are project-scoped and read-only. Only a SHA-256 hash is stored; the key is shown once.
  Lookups are cached for 60 s and revocation clears the cache entry immediately.
- **Dashboard sessions:** email and password (PBKDF2-SHA256, 600K iterations; unknown emails still
  compute a hash so timing does not reveal accounts), a random token in an HttpOnly, `SameSite=Strict`
  cookie, stored hashed in a `sessions` table. Sign-in is rate limited per client IP.
- **Invitations and password reset:** a member added without a password gets an invitation email;
  "Forgot your password?" emails a reset link. Both carry a random 256-bit token that is stored only as
  a SHA-256 hash in `auth_tokens` (migration 0010), works once, and expires (invitation 7 days, reset 1
  hour). Using one sets the password, revokes the user's other open tokens, signs out every session and
  signs in. The reset request always answers `202` and does the lookup and the sending in a background
  queue, so neither the answer nor its timing reveals whether an account exists; at most 3 reset emails
  per user and hour. The token, reset and forgot endpoints share a per-IP limit of 10 per minute, like
  sign-in but in their own window. Mail goes through the alert SMTP settings; links point at
  `Auth__PublicUrl`.
- **Project selection:** session requests name the project in `X-Project-Id`; membership comes from
  `organization_members` (owner, admin, editor, viewer; `member` is a deprecated input alias for
  `editor`). Owners and admins see every organization project; editors and viewers can be restricted
  through `member_projects` and `all_projects=false`. Role, access, membership, project creation and
  project deletion changes invalidate the cached session immediately on the handling instance.
- **Account deletion:** `POST /api/v1/auth/account/delete` verifies the password and typed email,
  deletes the user in one PostgreSQL transaction, keeps project content with a null creator, scrubs
  the user's email from alert and digest recipient arrays, anonymizes `platform_audit.actor_email`,
  and clears sessions plus the cookie. Last owners with other members are refused; sole-member
  organizations require `delete_organizations=true` and go through the normal project-deletion queue.
- **Least privilege in StarRocks:** the Query API connects as a SELECT-only user; the deletion job has
  SELECT and DELETE. `root` is used only by init scripts and tests.

- **CORS** on the Query API is off unless configured; the dashboard is served from the same origin.
- **Public rate limit.** The Recommender limits `/recommend` and `/flags` per client IP (6,000 requests
  per minute by default, `Recommender__RequestsPerMinutePerIp`, `0` disables it) and answers `429` with
  `Retry-After: 60`. The local compose sets `0` so the load test can run; use 6,000 in production.
  `X-Forwarded-For` is honored only from `ForwardedHeaders__TrustedNetworks`. Server-to-server callers
  can skip the limit when their networks are listed in `Recommender__RateLimitExemptNetworks`.

### Single sign-on (OIDC and SAML)

Each organization enables one protocol at a time: an `organization_sso` row with protocol `oidc` or
`saml`. Enabling one while the other protocol is enabled answers `409 sso.other_protocol_enabled`, both
on `PUT /sso/oidc` and `PUT /sso/saml`. The organization also has owner-declared email domains
(`organization_sso_domains`). A domain belongs to at most one organization; there is no DNS
verification, so an owner can claim any domain. The OIDC client secret is encrypted with AES-GCM through
the destinations `SecretBox` with a separate `Sso:EncryptionKey` (`SSO_ENCRYPTION_KEY`); the API
exposes only `has_client_secret`. The SAML IdP signing certificate is public: it is normalized to
base64 DER, validated on save (RSA key of at least 2048 bits, not expired) and stored as-is. The SAML
row uses `issuer` as the IdP entity ID, `idp_sso_url` as the HTTP-Redirect SSO endpoint and
`idp_certificate` as the signing certificate; `client_id` and `client_secret_encrypted` are NULL.

Sign-in flow:

```
dashboard              Query API                    Redis                 IdP
POST /auth/sso/start -> domain -> enabled OIDC row
                        discovery (cached) + SSRF guard
                        state/nonce/PKCE verifier, binding -> GET sso:tx:<sha256(state)>
                        Set-Cookie rd_sso (Lax)
   <- redirect_url
browser ------------------------------------------------------------------> authorization_endpoint
                                                                          login + consent
browser -> GET /auth/sso/oidc/callback?code&state
                        GETDEL transaction, constant-time binding check
                        code -> token_endpoint (client_secret_basic/post, backchannel rewrite)
                        id_token -> jwks_uri (RS256/ES256, refetch on unknown kid)
                        validate iss/aud/azp/exp/iat/nonce/sub/email_verified, domain
                        provisioning transaction (per-organization advisory lock)
                        session row auth_method=oidc, Set-Cookie rd_session (Strict)
   <- 302 return_to or /#/login?sso_error=<code>
```

The start transaction lives for `Sso:TransactionSeconds` (600) and stores the organization, issuer,
client ID, nonce, PKCE verifier, SHA-256 of the browser-binding value, sanitized `return_to` and email
hint. `return_to` must start with `/#/` and contain neither `//` nor a backslash; anything else becomes
`/#/`. The authorization request uses `scope=openid email profile`, S256 PKCE and `login_hint`.

Token validation accepts only JWS compact tokens with `alg` RS256 or ES256; `none`, HMAC and any other
algorithm are rejected. The `kid` must exist in the discovered JWKS (one refetch on an unknown `kid`);
`kty`, `alg` when present and `use` when present must match, and `jku`, `jwk` and `x5u` headers are
ignored. `iss` must equal the configured issuer exactly, `aud` must be the client ID (or an array
containing it; with more than one audience `azp` must be the client ID), `exp` must be after
`now - Sso:ClockSkewSeconds`, `iat` no later than `now + skew`, `nonce` must match the transaction, the
subject must be 1-255 characters, and `email` must be present with `email_verified` true (boolean or the
string `"true"`). The email domain must still be one of the organization's domains.

Provisioning runs in one PostgreSQL transaction under the same `pg_advisory_xact_lock(organization_id)`
used by member changes. An existing identity `(organization, protocol, issuer, subject)` signs in as its
user, but if that user is no longer a member the result is `not_a_member` (no re-add). An existing user
with the email is only linked when they are already a member (a pending invitation keeps its invited role
and becomes active); SSO never adds a membership to an existing account. Only an email with no `users`
row is JIT-created, with the configured default role, all projects and `sso_only=true`. Removing a member
deletes that user's identities for the organization in the same transaction, so a removed member stays
removed until re-invited. SSO itself never creates an owner or admin; `users.sso_only` keeps such a user
out of the pending-invite state.

Sessions record `auth_method` (`password`, `oidc` or `saml`) and the `organization_id` for SSO
sessions (NULL for password sessions). The session's cached `MeResponse` contains only the projects of
that organization, so `/auth/me` and `X-Project-Id` cannot reach another organization's projects; the
API answers the usual `403` for them. Password change and account deletion are refused with
`403 auth.sso_session_not_allowed` in an SSO session; logout still works.

The two cookies have different SameSite needs. `rd_session` stays `SameSite=Strict`: the dashboard and
API share an origin, so the SPA's fetches are same-site, and a session set by the callback response is
sent on them. `rd_sso` binds the authorization request to the browser that started it; because the
callback is a cross-site top-level GET from the identity provider, a Strict cookie would not be sent at
all, while Lax cookies are sent on top-level GET navigations. It is HttpOnly, limited to
`/api/v1/auth/sso`, lives as long as the transaction and is deleted by the callback; the stored value is
only its SHA-256 hash and the comparison is constant-time.

SAML uses the same domain routing and provisioning. The SP identifiers derive from `Auth:PublicUrl`:
the entity ID and metadata URL are `{PublicUrl}/api/v1/auth/sso/saml/metadata`, the ACS is
`{PublicUrl}/api/v1/auth/sso/saml/acs`; `GET /api/v1/sso` always returns them in
`saml_service_provider`, even before a SAML row exists. The metadata endpoint is public, served as
`application/samlmetadata+xml` and built with `XmlWriter`. Start creates an `AuthnRequest` with a random
`_` + 32 hex request ID and a 32-byte base64url `RelayState`; the request is DEFLATE-compressed, base64
encoded and URL encoded into the HTTP-Redirect URL. The Redis transaction under
`sso:saml:{sha256(RelayState)}` stores the organization, IdP entity ID, request ID, SHA-256 of the
binding value, sanitized `return_to` and the email hint, and the same Lax `rd_sso` cookie is set.

```
browser              Query API                  Redis               IdP
POST /auth/sso/start -> domain -> enabled SAML row
                        AuthnRequest (deflate+base64)
                        SET sso:saml:<sha256(RelayState)> (TTL TransactionSeconds)
   <- redirect_url (SAMLRequest+RelayState)
browser --------------------------------------------------------> SSO endpoint
                                                                 login
browser -> POST /auth/sso/saml/acs (form, cross-site; no cookies)
                        GETDEL transaction
                        validate + verify assertion with the configured certificate
                        SET NX sso:saml:replay:<...> until NotOnOrAfter+skew
                        provisioning transaction
                        SET sso:saml:done:<sha256(ticket)> (60 s)
   <- 302 /api/v1/auth/sso/saml/complete?ticket=...
browser -> GET /auth/sso/saml/complete (Lax rd_sso is sent)
                        GETDEL sso:saml:done:<sha256(ticket)>, constant-time binding check
                        session row auth_method=saml, Set-Cookie rd_session (Strict)
   <- 302 return_to or /#/login?sso_error=<code>
```

The ACS never creates a session: it posts to a one-time completion URL, and that top-level GET carries
the Lax binding cookie. Validation requires a `samlp:Response` 2.0 whose Destination, InResponseTo and
Status (`Success`) are correct, exactly one direct `saml:Assertion` (no encrypted assertion), and exactly
one direct `ds:Signature` referencing that assertion's ID. The signature algorithm allowlist is
exclusive C14N without comments, RSA-SHA256 and SHA-256, with only enveloped-signature followed by
exclusive C14N transforms; anything else is rejected before `SignedXml` runs. `SignedXml` resolves IDs
only to the inspected assertion (wrapping defense), duplicate IDs are rejected and the configured
certificate is always used instead of `KeyInfo`. The assertion issuer, Conditions (both bounds), audience
restriction, bearer SubjectConfirmation (Recipient, InResponseTo, NotOnOrAfter), NameID (a single text
node, 1-255 characters) and email (single-valued attribute from an allowlist, otherwise an email-format
NameID) are checked. The email domain must be one of the organization's domains. Assertion IDs are
recorded with `SET NX` until `NotOnOrAfter + Sso:ClockSkewSeconds`, so a replay fails closed (Redis
unavailable also rejects). All failures except a non-Success status and email/domain problems map to
`sso_error=invalid_response`; a non-Success status maps to `idp_error` and email/domain problems to
`email_not_allowed`.

`System.Security.Cryptography.Xml` is available in the .NET 10 shared framework, so no package reference
is needed. Native AOT still trims the reflection-based algorithm maps, so startup registers a concrete
SHA-256 `HashAlgorithm` subclass at `SignedXml.XmlDsigSHA256Url` plus the RSA-SHA256
formatter/deformatter under their assembly-qualified names, each with `[DynamicDependency]` on its
public parameterless constructor. The only warning suppressions are method-scoped `IL2026`/`IL3050` on
the `SignedXml` constructor call site; the payload's algorithm allowlist keeps XSLT and dynamic code
out, and no `TrimmerRootAssembly` is used. Unsupported: encrypted assertions, IdP-initiated SSO,
single logout, signed AuthnRequests and metadata URL import.

Server-to-server calls (discovery, token, JWKS) go through a dedicated `HttpClient` with a
`SocketsHttpHandler` connect callback shared with the webhook guard: private, loopback, link-local and
multicast addresses are refused unless `Sso:AllowPrivateIdentityProviders`; automatic redirects are off,
responses are capped at 1 MB and the timeout is `Sso:HttpTimeoutSeconds`. Issuers must use `https`
unless `Sso:AllowHttpIssuers`. `Sso:BackchannelRewrites` replaces an absolute base URL prefix only on
those server calls (the local stack maps `http://localhost:5556` to `http://dex:5556`); the issuer
comparison, the discovery document's `authorization_endpoint` and the browser redirect are never
rewritten.

Enforcement (`organizations.sso_enforced`) requires an enabled OIDC or SAML configuration and at least one
domain. Turning it on deletes every `auth_method='password'` session of non-owner members in the
organization and invalidates their session cache after the commit. Password sign-in answers
`403 auth.sso_required` only after the password was verified, so a wrong password still gets `401`;
password change and reset are refused (the reset request still answers `202` and sends nothing), while
invitations can still be created. Owners are exempt and keep password sign-in as a break-glass.

### SCIM provisioning

SCIM manages organization membership, not projects: the bearer token identifies the organization
(`scim_tokens.organization_id`) and no `X-Project-Id` is involved. Owners create tokens under
`/api/v1/sso/scim-tokens`; the response is the only place the `scim_<64 hex>` secret appears, the table
stores only its SHA-256 hash and a display prefix, and at most `Scim:MaxTokensPerOrganization` (5)
active tokens exist per organization. `last_used_at` is refreshed at most once per
`Scim:LastUsedUpdateSeconds` (60) so a provisioning burst does not write on every request. The API is
served at `/scim/v2` and nginx proxies `/scim/` to it; the URL shown to owners is
`Auth:PublicUrl` + `/scim/v2`.

`scim_users (organization_id, user_id)` is only link metadata: `external_id` and the access to restore
(`role`, `all_projects`, `project_ids`). The resource `active` is exactly "the user is a member of the
token's organization"; the list, filter, get, replace, patch and delete paths share one visibility
condition (member OR any link in the organization), so a deactivated user stays readable. The resource
`id` is the `users.id` and `userName` is the email.

Creating a user validates `userName` as an email (lower-cased, at most 254 characters) and, when the
organization has SSO domains, requires its domain. An unknown email creates an `sso_only` user without
a password (not a pending invitation); an existing account that is not a member gains a membership (an
owner-issued token is equivalent to an owner adding a member). Both use all projects and the OIDC
`default_role` when an OIDC row exists, otherwise `viewer`. The membership, user and `scim_users` row
are written in one transaction under `pg_advisory_xact_lock(organization_id)`. Already being a member,
or having an existing SCIM link, answers `409 uniqueness`. `active=false` on create writes the link but
no membership. Owners and admins are visible but immutable through SCIM: `PUT`, `PATCH` and `DELETE` on
them answer `403`, and creating a user for an owner/admin email answers `409`.

Deactivation runs under the organization advisory lock and is idempotent: it copies the member's
current role, `all_projects` and `member_projects` ids into the link (inserting it if missing), then
removes the membership and the organization's `user_identities` (the same statements as removing a
member, so `member_projects` cascades), and invalidates the user's auth cache after the commit.
Reactivation re-adds the membership with the stored role and access, inserting only `member_projects`
rows whose projects still belong to the organization. Both paths run unconditionally and build the
response from the state read inside the same transaction. Removing a member in the dashboard deletes
that organization's SCIM link in the same transaction; re-adding the user through `/members` makes SCIM
show them active again. `DELETE` removes the membership and the link; an `sso_only` user with no
password and no memberships left is deleted. `PUT` is a full replace but cannot change
`userName` (`400 mutability`); `PATCH` accepts `add`/`replace`/`remove` case-insensitively, boolean or
string booleans, `path` plus `value`, and the value-object form used by Entra. Unknown attributes are
ignored; removing a required attribute answers `400 noTarget`.

Lists accept only `userName eq "<value>"` (case-insensitive) and `externalId eq "<value>"`; any other
filter answers `400 invalidFilter`. `startIndex` is 1-based (values below 1 become 1), `count` defaults
to 100, is capped at `Scim:MaxPageSize` (200) and may be 0. Responses use
`application/scim+json; charset=utf-8`; request bodies may be `application/scim+json` or
`application/json` and are capped at 64 KB. Errors follow the SCIM Error schema with a string `status`.
The protocol JSON has its own source-generated serializer with camelCase names (the API's global
snake_case policy is unchanged), including the capitalised `Resources` field of a ListResponse.

Every `/scim/v2` call is authenticated before rate limiting: a missing, unknown or revoked token
answers `401` with `WWW-Authenticate: Bearer` unless the per-IP unauthenticated limit
(`Scim:UnauthenticatedRequestsPerMinute`, 60) is exhausted first, which answers `429`. Valid tokens
partition the fixed-window limiter as `scim:token:<id>` at `Scim:RequestsPerMinute` (1,200 by default,
enough for Entra's burst) and get a SCIM body with `Retry-After` on rejection. Valid token hashes are
cached in memory for `Scim:TokenCacheSeconds` (30 s); the revoking instance evicts the entry at once and
other instances converge within the TTL. Every request, including discovery, get and list, logs the
organization id, token id, operation (`users.list`, `users.get`, `users.create`, `users.patch`,
`discovery.schemas`, ...) and final status; never the token or an email. Groups are not implemented. Identity providers differ on deactivation: Okta only sends
`active=false` (never `DELETE`), while Entra may delete; the semantics above keep both usable. SAML is
still out of scope.

## 8. Deletion requests

Deletes are expensive in StarRocks: each `DELETE` on a Duplicate Key table adds delete predicates that
every later scan and compaction must evaluate. Requests are therefore collected and processed by a
periodic job (daily by default), with one `DELETE ... WHERE project_id = ? AND distinct_id IN (...)`
per project and chunk of 500 IDs.

For each batch the job:

1. locks the affected distinct IDs with the same advisory locks the identity worker uses;
2. deletes the events from StarRocks first (idempotent, safe to repeat);
3. in one PostgreSQL transaction removes the mappings and persons, writes tombstones (`is_deleted`,
   `version + 1`, empty properties) to the outbox, and marks the requests processed;
4. later, purges the tombstones from StarRocks. A tombstone cannot be resurrected by an older message,
   because updates for one key always go to the same Kafka partition and are applied in order.

Requests must be at least ten minutes old so events still in flight in Kafka are deleted too. Raw events
remain in Kafka for its seven-day retention, which is within the 30-day deletion target.

## 9. Performance results

Measured with `deploy/local/load-test.ps1` on one machine (16 CPU, 15 GB for Docker) shared by the load
generator, Kafka, single-node StarRocks and PostgreSQL. Treat the numbers as relative.

| Ingestion scenario | Achieved | p99 | Lost | Freshness |
|---|---|---|---|---|
| 10K/s, batch 10 | 9,999/s | 7.0 ms | 0 / 300K | - |
| 10K/s sustained, batch 50 | 10,000/s | 7.4 ms | 0 / 600K | 3.9 s |
| 50K/s peak, batch 100 | 49,975/s | 9.2 ms | 0 / 1M | 10.6 s |

One methodology finding: running the generator from the Windows host gave a p99 of 0.4-1.5 s, entirely
caused by Docker Desktop's port forwarding. Running it inside the compose network gave the numbers
above.

| Query over 100M events, 30 days | p95 |
|---|---|
| Trend, total, daily | 110 ms |
| Trend, unique users | 1,135 ms |
| Trend with person property filter | 779 ms |
| Funnel, 3 steps, exact | 4,128 ms |
| Funnel, 3 steps, 10% sample | 790 ms |
| Events of one person | 28 ms |

Unique users is at the edge of its target and the exact funnel misses it on one node. Both are
CPU-bound in StarRocks and should be re-measured on a multi-node cluster; the next steps would be daily
pre-aggregated tables and HLL sketches for unique counts.

Cohorts were measured on a 30M-event seed (the 100M run hit host memory limits), each against its own
baseline on the same data. The largest cohort (434K persons, ~580K distinct IDs) is calculated in
434 ms. With it as a filter: trend total 60 -> 215 ms, unique users 563 -> 775 ms, funnel with 10%
sampling 237 -> 522 ms; a funnel filtered to a small cohort gets faster (1,314 -> 233 ms). The first
version of the unique-users query joined the cohort on raw events and cost 1,200 ms; joining after the
`(distinct_id, bucket)` pre-aggregation gives identical results at 775 ms. On raw-event queries the
overhead is still above the 20% we aimed for, though far inside the latency targets; a narrower
membership representation (for example a per-cohort bitmap of person hashes) would be the next step if
it matters.

Recommendations on the same 30M-event seed with 2,000 items: the public Recommender answered 22K
requests/s from 16 concurrent clients with p50 0.5 ms and p99 3.6 ms (target 15 ms), measured inside the
compose network. The worker calculates co_viewed in 2.8 s and the other models in under 1 s; the
hit-rate query takes 2.0 s. Reading `item_id` from its column instead of `properties` saved only 7%
(216 vs. 231 ms) because flat JSON already extracts frequent keys; the column stays for simpler SQL.

RFM and lifecycle on the same 30M-event seed (1.5M purchases, 525K customers), measured one query at a
time after the full run was stopped by host memory pressure: RFM over all customers 0.6 s (1.1 s with a
person property filter while a cohort refresh was running), weekly lifecycle over every event with a
90-day look-back 0.8 s, daily purchase lifecycle with a 365-day look-back 0.46 s, and the first
calculation of an `rfm_segment` cohort with 103K persons 0.7 s.

## 10. AI insights

The Query API turns a natural-language question into a trend or funnel definition and never lets the model write SQL. The prompt contains event, property and column names from project metadata, today's date in the project time zone, and up to 150 recent events. The model returns JSON; ReapDeep checks event/action/property names, then deserializes the definition into `TrendRequest` or `FunnelRequest` and runs the same validation as the editor endpoints (date range, interval, metrics, series/step counts, filters, breakdowns and property syntax) without executing StarRocks SQL. A definition that fails validation is rejected with `422 ai.invalid_query` instead of being returned and failing later.

Conversations are stateless. The client may send `context` with the previous kind, the previous definition and up to five earlier questions (each 1-500 characters); the previous definition is capped at 8 KB, validated before the model is called, and placed inside the model's `data` object rather than the instructions. The cache key already covers the model input, so it naturally includes the context. The dashboard keeps the transcript in memory only; switching project or pressing "New conversation" discards it. A follow-up returns a full definition, which the transcript runs through the normal trends/funnels API and renders with the existing chart components.

A dashboard draft uses the same metadata and one model call, but returns 2-8 trend, funnel or retention definitions. The server checks every event, action and property name against the project, injects the last 30 days and runs each definition through the same validation as the query endpoints; an invalid suggestion is dropped with a warning, and fewer than two valid insights are rejected with `422 ai.invalid_dashboard_draft`. Valid definitions are converted to the saved editor shape (the shape the dashboard tiles and alerts read), without dates: the dashboard range applies to every tile. Nothing is written during the draft. The preview stays in the browser; "Create dashboard" sends the included insights to `POST /api/v1/dashboards/from-draft`, which validates them again and creates the insights, the dashboard and the ordered `dashboard_items` in one PostgreSQL transaction. The bulk endpoint is not AI-gated and can be used without a model.

Providers are configured as named `Ai:Providers` profiles (OpenAI-compatible, Anthropic, Ollama or fake) with one default; organizations can choose an available profile, falling back to the default when a pinned profile becomes unavailable. Each call resolves the effective profile before building the cache key (profile name and model included), and the shared retry loop handles transient HTTP errors for both OpenAI-compatible and Anthropic adapters. Usage is recorded once per call in PostgreSQL `ai_usage_tasks` by UTC day, task, provider and model (calls, failures, cache hits, input/cached/output tokens and estimated micro-USD cost), and exported as OpenTelemetry counters/histogram on the `ReapDeep` meter; `GET /api/v1/organization/ai/usage` aggregates it for the organization's accessible projects. The `tools/ReapDeep.AiEval` console scores a fixed 30-case `/ai/query` dataset against the running API and reports pass rate, per-field accuracy, latency and the usage delta.

## 11. Testing

The system is verified end to end against the real stack rather than with mocks:

| Script | What it proves |
|---|---|
| `identity-test.ps1` | all identity rules, replays, outbox ordering, the colocated `LEFT JOIN` |
| `query-test.ps1` | every query type against data with known answers, EXPLAIN plans, latency |
| `deletion-test.ps1` | person and distinct ID deletion, returning users, tombstone purge, removal from cohorts |
| `cohort-test.ps1` | cohort rules against known answers (identity merge, negation, OR, static lists, actions), history snapshots and `as_of` filters, the flag-use deletion guard, filters and breakdowns, 404/409, recalculation, purge |
| `alerts-test.ps1` | alert validation, firing and resolving against known values, signed webhooks received by a local listener, trend/funnel/RFM metrics, in-app notifications and per-kind preferences, change and formula conditions, error states, cascade on insight deletion |
| `destinations-test.ps1` | signed webhook batches and event filters, pause/resume, failing receivers, a customer Kafka topic, a customer S3 export with gzip NDJSON, write-only secrets and member access |
| `rfm-lifecycle-test.ps1` | one customer per RFM segment with known scores (ties, merged identities, orders without `order_id`, invalid amounts), `rfm_segment` cohorts, every lifecycle state per day and the look-back |
| `auth-test.ps1`, `settings-test.ps1` | sessions, roles, API keys, CORS, forwarded headers, StarRocks grants |
| `sso-test.ps1` | OIDC discovery, authorization code + PKCE with the local Dex profile, JIT provisioning and a second login, callback replay, binding-cookie mismatch, email-domain rejection, enforcement and cleanup |
| `scim-test.ps1` | SCIM 2.0 through nginx: discovery, token auth, create, filters, pagination, duplicate/domain errors, Entra and standard PATCH, PUT, protected owner, delete, revocation, domain cleanup |
| `web-test.ps1` | visitors, pageviews, sessions, bounces and durations against hand-built sessions (including a merged identity, a session without a pageview, a pageview without a session and an earlier custom event), local-time buckets, the previous period, entry pages, referrers, UTM values, devices, filters, cache, access and project isolation |
| `heatmap-test.ps1` | disabled/enabled autocapture ingestion, known-answer bins, selectors/visitors, page list and host, viewport filters, rage clicks, validation, read-key access and project isolation |
| `experiments-test.ps1` | conversion, funnel, window and revenue results against hand-built data with z, t, p and intervals from scipy, secondary metrics, sample size, result notifications, excluded persons, conversions before exposure, SRM on skewed data, the variant lock, access and project isolation |
| `flags-test.ps1` | variant and rollout shares over 6,000 identities, stable assignment, person-property and cohort targeting, the cohort-targeting deletion guard, access, exposure events and project isolation |
| `dashboard-test.ps1`, `insights-test.ps1` | headless Chrome over the DevTools Protocol, every tab and dashboards; funnel and property correlation |
| `load-test.ps1` | throughput, latency, loss and freshness; the 100M-event query benchmark |

Unit tests cover the pure logic: the SQL builder's mandatory filters and parameterization, the cohort rule
compiler and its validation, the experiment statistics against scipy reference values, the RFM segment map and the RFM, lifecycle, web analytics and heatmap SQL, time range
parsing and bucketing, password hashing and user agent parsing. CI builds everything and runs the SDK and
unit tests on every push.

## Data quality

Definition rows carry an optional description and, for properties, the set of observed types. Ingestion tracks one definition per `(project, scope, name, type)` so a property seen as a number and later as a string records both types without changing the first stored `property_type`; the schema report compares last-90-day definitions in PostgreSQL and never queries StarRocks. Descriptions are editable through the definitions endpoints and returned by `GET /api/v1/metadata`. Similar names come from a pure function (normalized equality, bounded Damerau-Levenshtein distance and a fixed synonym list); AI suggestions use the existing `insight_explain` feature and receive names only.

Sensitive-data detection runs in ingestion after Kafka acknowledgement, checks top-level event strings and `$set` / `$set_once` values, and deduplicates by `(project, scope, property, kind)` for an hour. The `hits` count is therefore counted at most once per hour per ingestion instance. The findings table keeps names, kinds, an example event and counts only; it never stores a value. Each project/scope keeps at most 10,000 property keys; beyond the cap new names are not checked and a single warning is logged. A new finding inserts one `sensitive_data` notification in the same transaction. The check is controlled by `projects.sensitive_data_scan`, which the 30-second ingestion project cache reads; it does not modify or drop events.

## 12. Known limits and what production would need

- Multi-node StarRocks and Kafka replication, then a repeat of the benchmark.
- Observability exists for the local stack (OTLP to Grafana, a provisioned dashboard, health checks and a
  Routine Load watchdog), but production would need an external collector, long-term storage, paging and
  retention policies.
- Redis carries the session and API-key cache, request quotas and the result cache. It is optional: without
  it every Query API instance reads PostgreSQL and counts quotas on its own, results are not cached, and
  ingestion stops enforcing the per-project event quota.
- Invitation and password reset e-mails need SMTP. Without it managers share single-use links themselves
  and "Forgot your password?" answers `503`.

### Session replay

Replay is a separate SDK entry (`@reapdeep/js/replay`) built with `@rrweb/record`; the main entry and the autocapture entry keep their size budgets. Inputs are always masked, `.rd-mask` text and `.rd-no-capture` elements are blocked, and canvas, cross-origin iframes, fonts, network and console capture stay off. Sampling uses FNV-1a of the session id, shared with ingestion, so the client and server agree without storing a sampling decision.

Events are buffered, serialized as NDJSON and gzip-compressed in the browser. The ingestion endpoint `POST /replay` validates ids, timestamps and a decoded payload limit of 1,500,000 bytes but never decompresses. It writes the object first and then upserts `replay_sessions`/`replay_chunks` in Postgres; chunks do not go through Kafka and have a separate Redis chunks-per-minute quota. The object key is `replay/{project_id}/{session_id}/{window_id}/{seq:D8}`, where `window_id` is a per-tab id stored in `sessionStorage` so two tabs cannot overwrite each other's sequence numbers. Each window starts with an rrweb full snapshot.

The Query API lists and streams recordings from Postgres and the S3-compatible store. A batched chunk endpoint keeps small chunk downloads inside the query quota; the player fetches one window at a time and shows a window selector when a session has more than one. The player is a separate Vite entry (`replay.html`, `@rrweb/replay`) embedded by the main dashboard in an iframe. It has a deliberately relaxed CSP for inline styles and external images/fonts because the rebuilt page needs them; the main dashboard keeps its strict CSP and adds only `frame-src 'self'`. The replay page sends `Referrer-Policy: no-referrer`, so external image/font requests do not carry the dashboard URL.

Retention is `Replay:RetentionDays`; the person worker marks expired sessions deleted, removes objects by session prefix and then deletes the rows. Person deletion marks the person's sessions deleted in the same transaction that removes the mappings; project deletion removes the project prefix independently of the cascaded metadata. The local compose uses SeaweedFS (`chrislusf/seaweedfs:4.56`, Apache-2.0) behind the same `ObjectStore` interface used for AWS S3 or R2. Anonymous access to the local store is disabled by an S3 identity config generated from `OBJECT_STORE_ACCESS_KEY`/`OBJECT_STORE_SECRET_KEY`; the migrate job creates the bucket idempotently.
