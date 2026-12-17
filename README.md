# ReapDeep

[![CI](https://github.com/guvenimat/ReapDeep/actions/workflows/ci.yml/badge.svg)](https://github.com/guvenimat/ReapDeep/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache%202.0-blue.svg)](LICENSE)

Multi-tenant, high-performance web product analytics with built-in recommendations.
A tiny JavaScript SDK captures events, a Native AOT .NET ingestion API writes them to Kafka,
StarRocks makes them queryable within seconds, and a React dashboard answers trend, funnel,
retention, path and person questions over hundreds of millions of events.

![A tour of the dashboard: overview, web analytics, trend formula with a chart note, a trend of an action, funnel, lifecycle, RFM, cohort, a feature flag targeting a cohort, experiment results, alerts and AI insights](docs/images/tour.gif)

- **Analyses:** trends (totals, unique users, sum/average/median/p90 of a property, formulas such as `A / B`, comparison with the previous period, breakdowns), funnels with conversion windows, time to convert and the list of persons who dropped off at each step (savable as a cohort), weekly or daily retention cohorts, user paths, lifecycle (new, returning, resurrecting, dormant), RFM customer segments, a live event stream and person profiles; any of them can be saved and arranged on dashboards.
- **Web analytics:** a ready-made traffic page with visitors, pageviews, sessions, bounce rate and session duration against the previous period, visitors and pageviews over time, top and entry pages, referrers and UTM source, medium and campaign, and device type, browser and OS.
- **Autocapture and heatmaps:** an optional separate SDK entry point records clicks, form submits and changes, plus rage clicks; a project switch controls ingestion, and the Heatmaps tab overlays click density on a page with viewport filters. Input values are never captured.
- **Session replay:** an optional `@rrweb/record` entry point stores DOM snapshots and interactions in an S3-compatible object store, with input masking, `.rd-mask`/`.rd-no-capture`, deterministic sampling, retention and person/project deletion; a separate isolated player replays a recording next to its event timeline. Recordings come from real browsers only.
- **Recommendations:** a product catalog plus popular, trending, viewed-together and bought-together suggestions, served to your site by a public endpoint from memory, measured offline with a hit-rate check and live with impression and click events.
- **Alerts:** a saved trend notifies a webhook, a Slack channel or e-mail addresses when it goes above or below a threshold, or grows or drops by a percentage against the previous window; webhook payloads are signed with HMAC-SHA256 and failed deliveries are retried.
- **Destinations:** stream a project's events to a customer webhook or Kafka topic, or export a UTC day to the customer's S3-compatible bucket as gzip NDJSON; delivery is at-least-once, webhook batches are signed, and the destination status, retries and S3 export history are managed from the dashboard.
- **Feature flags:** on/off flags and multivariate flags with a rollout percentage and person property targeting, evaluated from memory by the public Recommender; every read in the SDK sends a `$feature_flag_called` exposure event with the flag key and variant.
- **Experiments:** an A/B test on a multivariate flag with an event conversion, funnel or revenue-per-person goal, counted after each person's first exposure; a two-proportion z-test or Welch's t-test against the control with 95% confidence intervals, and a sample ratio mismatch check.
- **Cohorts:** segments defined by behavior ("viewed a product 3+ times in 30 days but did not buy") or person properties, or uploaded as a list; every analysis can filter or break down by them.
- **Fast ingestion:** 50K events/s on a single machine with p99 under 10 ms; a `202` response means the event is durably in Kafka.
- **Fresh data:** events are queryable in 4-11 s (Kafka -> StarRocks Routine Load).
- **Identity resolution:** anonymous visitors are merged into identified users; their earlier events count as the same person in trends and funnels.
- **Multi-tenant by design:** shared tables keyed by `project_id`; every StarRocks query comes from a single SQL builder that always adds the project and time filters.
- **Small footprint:** ~3.1 KB gzip SDK with no dependencies, a separate replay entry point, 30-50 MB ingestion process, dashboard without chart or UI libraries; the standalone replay player uses `@rrweb/replay` as a DOM rendering library, not a UI kit.
- **Permissive licensing:** Apache 2.0 for this repo; code dependencies are under MIT, Apache 2.0, BSD-2-Clause (librdkafka, bundled with Confluent.Kafka) or the PostgreSQL License (Npgsql), the rrweb packages are MIT, the self-hosted Inter font is under the SIL Open Font License 1.1, and the local S3-compatible SeaweedFS service is Apache-2.0.

## Architecture

The design decisions, alternatives and measurements behind each component are written up in
[docs/architecture.md](docs/architecture.md), and the customer-facing endpoints are described in
[docs/openapi.yaml](docs/openapi.yaml). The key choices are summarized as decision records in
[docs/adr](docs/adr): [StarRocks for events](docs/adr/0001-starrocks-for-events.md),
[a durable 202 through Kafka](docs/adr/0002-durable-202-through-kafka.md),
[shared tables behind one SQL builder](docs/adr/0003-shared-tables-one-sql-builder.md),
[persons in PostgreSQL with an outbox](docs/adr/0004-persons-in-postgres-with-outbox.md),
[a public in-memory Recommender](docs/adr/0005-public-recommender-service.md) and
[customers on public interfaces only](docs/adr/0006-customers-use-public-interfaces.md).

```mermaid
flowchart LR
    SDK["JS SDK<br/>browser"] -->|"POST /capture"| ING["Ingestion API<br/>.NET, Native AOT"]
    ING -->|"acks=all, idempotent"| K[("Kafka<br/>events")]
    K -->|"Routine Load"| SR[("StarRocks<br/>events, persons,<br/>person_distinct_ids")]
    K -->|"$identify / $set"| PW["Person worker<br/>.NET, Native AOT"]
    PW -->|"persons + outbox<br/>one transaction"| PG[("PostgreSQL<br/>metadata, persons")]
    PG -->|"outbox publisher"| KU[("Kafka<br/>person updates")]
    KU -->|"Routine Load<br/>merge_condition = version"| SR
    QA["Query API<br/>.NET, Native AOT"] --> SR
    QA --> PG
    DB["Dashboard<br/>React"] -->|"/api"| QA
    PW -->|"cohorts, recommendations"| SR
    RC["Recommender<br/>.NET, Native AOT"] -->|"catalog + lists, in memory"| PG
    SDK -->|"GET /recommend, GET /flags"| RC
```

| Component | Path | Stack |
|---|---|---|
| Ingestion API | `src/ReapDeep.Ingestion` | .NET 10 Minimal API, Native AOT, Confluent.Kafka |
| Person worker | `src/ReapDeep.PersonWorker` | .NET 10 Worker, Native AOT, transactional outbox |
| Query API | `src/ReapDeep.QueryApi` | .NET 10 Minimal API, Native AOT, MySqlConnector, Npgsql + Dapper.AOT |
| Recommender | `src/ReapDeep.Recommender` | .NET 10 Minimal API, Native AOT, public `GET /recommend` and `GET /flags` |
| JS SDK | `sdk/js` | TypeScript, esbuild (ESM + IIFE) |
| Dashboard | `dashboard` | React 19, TypeScript, Vite, hand-written SVG charts |
| Load test | `tests/ReapDeep.LoadTest` | .NET 10 console app |
| Local stack | `deploy/local` | Docker Compose: Kafka 4.1 (KRaft), StarRocks 4.0, PostgreSQL 17 |

### How it works

- **Ingestion.** The API validates the project key, parses the user agent, corrects client clock skew using `sent_at`, resolves the client IP to an ISO country code (DB-IP Lite) before anonymization, and promotes common properties (URL, UTM, browser, OS, device) to columns. It returns `202` only after Kafka acknowledges every event in the batch, and `503` otherwise. The SDK retries with the same `event_id`. Messages are keyed by `{project_id}:{distinct_id}`, so the events of one visitor stay in order on one partition and person properties are applied in the order they were sent, even after the person worker falls behind.
- **Quota and privacy.** Each project may send 2,000 events per second by default (`Ingestion__EventsPerSecondPerProject`, or `projects.ingest_events_per_second` per project, `0` for unlimited); past it the batch is refused with `429` and `Retry-After: 1`, which the SDK retries. Visitor IP addresses are anonymized before they are stored (the last octet of IPv4, everything after the first 48 bits of IPv6); owners and admins can turn this off per project in Settings. When a project's autocapture switch is off, ingestion silently drops `$autocapture` and `$rageclick`; the rest of the batch is accepted and the dropped events count as received, not rejected.
- **Duplicates.** Retries are dropped at the door: each client `event_id` is claimed in Redis (`SET NX`, per project, 10 minutes by default, `Ingestion__DedupSeconds`) before it is written to Kafka, and the claims of the events Kafka did not acknowledge are released again, so the retry after a `503` is not mistaken for a duplicate. The response counts them as `duplicates`. If Redis is down, ingestion keeps accepting and the query-time `deduplicate` option still applies; the event list never shows an `event_id` twice.
- **Dead letters.** An identity event the person worker cannot parse, or that fails in PostgreSQL with a non-transient error, goes to the `events_dead_letter` topic (30-day retention) with its stage, error and source offset in the headers, instead of being skipped silently. Transient database errors are retried with backoff.
- **Storage.** `events` is a Duplicate Key table partitioned by day. `persons` and `person_distinct_ids` are Primary Key tables. `events` and `person_distinct_ids` share a colocate group distributed by `HASH(project_id, distinct_id)`, so the person join runs locally on each node.
- **Identity.** PostgreSQL is the source of truth for persons. The worker applies merge rules (two identified persons are never merged) and writes changes to an outbox in the same transaction. Consecutive identity events are micro-batched: the consumer collects up to `Identity:BatchMaxMessages` (1000) messages for at most `Identity:BatchMaxWaitMilliseconds` (50 ms) and applies the identity events among them in one transaction, still in event order and with the same per-event SQL. A `$groupidentify` or an unparsable message ends the shared transaction and is handled on its own; messages without identity work are skipped. If that transaction fails, it is rolled back and its events are retried one by one through the single-event path with the usual backoff and dead-letter rules. Kafka offsets are stored only after the whole batch is committed or handled, so a crash replays the batch and the idempotent writes absorb it. Each property remembers the event time it was set at, so a late or out-of-order `$set`, `$set_once` or `$unset` (for example an anonymous visitor's, processed after their `$identify` once the worker catches up) never overwrites a newer value. A publisher forwards them to Kafka, and StarRocks applies them in version order.
- **Groups.** Events can carry `$groups` as an object such as `{"company":"acme","team":"growth"}` (at most five valid entries per event); each entry snapshots the group at event time and needs no schema or routine-load change. The ingestion API validates the entries and registers group types in PostgreSQL (at most five active types per project, with tombstones for deleted types), and creates empty groups on first sighting. `$groupidentify` (`$group_type`, `$group_key`, `$group_set`, `$group_set_once`, `$group_unset`) applies group properties in the person worker, with per-property times so late events cannot overwrite newer values. A background writer mirrors changed groups to StarRocks. Trends support `unique_groups` with a required `group_type`; funnels can aggregate by a group type; group filters and breakdowns use current group properties. Group analytics is supported only by trends and funnels; retention, paths, lifecycle, stickiness, RFM, web analytics, cohorts, experiments and alert root cause reject group options. The Groups tab lists groups, searches keys and property values, shows a group's properties, member count (last 30 days) and recent events, and lets managers delete a group or a group type.
- **Definitions.** The ingestion API keeps an in-memory set of the event names, event properties and `$set` / `$set_once` person properties it has seen per project, with an inferred type (string, number, boolean, datetime). New names are written to PostgreSQL (`event_definitions`, `property_definitions`) in batches every 10 s, and known names are refreshed at most once an hour, so the hot path never waits on the database. The dashboard's autocomplete reads them from `GET /api/v1/metadata`. Each project is capped at 10K names per scope.
- **Deletion.** Owners and admins request deletion of a person or a `distinct_id` (`POST /api/v1/deletion-requests`). A periodic batch job in the person worker (daily by default) deletes the events from StarRocks with one `DELETE` per project, removes the identity rows from PostgreSQL, and sends tombstones through the outbox so StarRocks drops the mappings and person properties in version order; the tombstones are purged later. Batching keeps StarRocks delete-predicate and compaction load low.
- **Recommendations.** Product events carry `item_id`, which ingestion stores in its own column. The person worker computes six models in StarRocks (popular, trending, co_viewed, bought_together and two co_viewed variants for A/B tests) and writes each project's lists to PostgreSQL. The Recommender answers `GET /recommend?api_key=pk_...` from an in-memory copy of the catalog and the lists, so it never queries StarRocks; stock and category are applied per request. Every item carries a deterministic `reason` (popular, trending, viewed together, bought together, similar content or a generic personal explanation) built from the model and the source item title, never from a person's history. Personalized lists (`for_you`) need a request signed by the store's backend.
- **Queries.** A person is `COALESCE(pdi.person_id, e.distinct_id)` over a `LEFT JOIN`, so anonymous events are never dropped. Date filters use UTC boundaries for partition pruning; the project time zone is used only for bucketing.

### Operations

- **Telemetry.** Ingestion, the Query API, the person worker and the Recommender share `ReapDeep.ServiceDefaults`, which exports traces, metrics and logs over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. The local stack sends them to `grafana/otel-lgtm` (Tempo, Prometheus, Loki, Grafana) at http://localhost:3005, where the provisioned *ReapDeep overview* dashboard shows events per second, duplicates, rejections and Kafka refusals, capture latency against the 50 ms target, the routine load jobs, query latency per route against the 1 s and 3 s targets, database latency, memory and recent warnings. MySqlConnector and Npgsql spans show each SQL statement.
- **Browser hardening.** nginx serves the dashboard with a strict Content-Security-Policy (scripts and connections only from its own origin; the dashboard cannot be framed, while the Heatmaps tab may embed a customer page from HTTPS or localhost with a script-only sandbox), `X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin` and a restrictive `Permissions-Policy`; the dashboard renders all event, person and catalog data as text, and CSV exports neutralize spreadsheet formulas.
- **Health checks.** Every service container has a Docker health check: the HTTP services answer `/healthz` (ingestion reports `503` until it has loaded the project keys, the Query API also checks PostgreSQL and StarRocks, the Recommender waits for its caches), and the person worker writes a heartbeat file from its Kafka loop.
- **Person worker backlog.** The person worker exports how many events it has not processed yet (`reapdeep_identity_consumer_lag`) and how many updates wait in the outbox (`reapdeep_outbox_pending`, `reapdeep_outbox_oldest_age`); the dashboard shows both as *Person worker backlog*.
- **Routine load watchdog.** The person worker reads `SHOW ROUTINE LOAD` every 30 s with its own `reapdeep_ops` user. A job that StarRocks paused after an outage (for example a backend that was briefly unavailable) is resumed automatically, at most once a minute. A job stopped by a message it cannot parse is never skipped automatically: it is reported in the logs and on the dashboard so an operator can inspect the message. Jobs paused by an operator are left alone. Rows StarRocks skips because it cannot load them (up to `max_error_number` per job) are not silent either: the watchdog logs each increase with the job's error log URL, exports `reapdeep_routine_load_error_rows`, and the dashboard shows them as *Rows filtered out*.
- **Resynchronizing persons.** PostgreSQL holds the truth for persons and identities; StarRocks receives them through Kafka, which keeps messages for seven days. If StarRocks lost them (a job blocked for longer, a restored volume), `docker compose --profile app run --rm person-worker resync-persons [--project <id>]` queues every person and distinct id again through the outbox; StarRocks applies them in version order. Persons deleted since then are not touched, because they no longer exist in PostgreSQL.
- **Several Query API instances.** Sessions and API keys are cached in Redis, not in process memory (`auth:session:*` for 30 s, `auth:key:*` for 60 s, 10 s for unknown keys), and every change that affects access (role change, removed member, password change, revoked key) deletes the cached entries, so a second instance never accepts a revoked session or key. Without Redis every request reads PostgreSQL. `docker compose --profile scale up -d query-api-2` starts a second instance on port 8003.
- **Alerts run apart from user queries.** The alert job runs in its own process (`alert-runner`, the Query API image with `Alerts__RunJob=true`); the API instances leave it off. It connects to StarRocks as `reapdeep_alerts` in the `rg_alerts` resource group (CPU weight 1, 20% memory, 2 concurrent queries), so a burst of alert checks cannot slow down the dashboard. Alerts are claimed with a lease, so several runners never check the same alert twice.
- **Query queue.** The Query API runs as `reapdeep_query` in the `rg_query` resource group (8 concurrent queries), and each request runs at most 4 of its queries at once. A query over a group's limit waits in the StarRocks query queue instead of failing, for at most 15 s, which is half of the Query API's 30 s command timeout. If it is still waiting then, or the queue is full, the API answers `503` with `Retry-After: 5` and "The analytics database is busy; try again in a few seconds". The settings (`enable_query_queue_select`, `enable_group_level_query_queue`, `query_queue_pending_timeout_second`) are StarRocks global variables that `ReapDeep.Migrations` sets on every run, so a recreated database gets them too. StarRocks copies them into each new connection, so services started before a change keep the old values until they reconnect.
- **Result cache.** Trend, funnel, retention, path, RFM and lifecycle results are cached in Redis for 45 s (`QueryApi__ResultCacheSeconds`, `0` turns it off), keyed by project, time zone, request body and the versions of the cohorts it uses, so a recalculated cohort is never served from an old entry. Responses carry `X-Cache: HIT` or `MISS`, and a request with `Cache-Control: no-cache` skips the cached copy. Without Redis every request runs its query.
- **Request quotas.** Project endpoints are limited per minute to 300 requests per user or API key and 1,200 per project (`QueryApi__RequestsPerMinutePerPrincipal`, `QueryApi__RequestsPerMinutePerProject`). The counters live in Redis, so the limit holds across instances; past it the API answers `429` with `Retry-After`. Without Redis each instance counts on its own.
- **Public endpoint limit.** The Recommender limits `/recommend` and `/flags` per client IP (`Recommender__RequestsPerMinutePerIp`, 6,000 by default; `0` turns it off) and answers `429` with `Retry-After: 60`. The local compose sets it to `0` so `load-test.ps1` can measure the 22K requests/s figure; set 6,000 in production. It honors `X-Forwarded-For` only from the networks in `ForwardedHeaders__TrustedNetworks`; set that list when it runs behind a proxy. Server-to-server callers can skip it: list their networks in `Recommender__RateLimitExemptNetworks` (CIDR list).
- **Errors.** Every error response is `{"error": "<message>", "code": "<area>.<name>", "field": "<field>"}`; clients branch on `code` (for example `action.name_taken`, `cohort.not_found`, `validation.required` with `field: "name"`), and `error` is the English text to show. The messages live in one `*Errors` catalog per feature (`CohortErrors`, `FlagRuleErrors` and so on); `Ensure`, `ApiResults` and the API exceptions only accept catalog entries, so a new message cannot be written inline.
- **Settings.** Each service reads typed settings (`*Options` classes next to the feature that uses them) from its `appsettings.json`, where every default lives; environment variables override them as `Section__Key` (for example `Cohorts__PollSeconds`). The values are validated when the service starts, so a missing or out-of-range setting stops it with a message such as `SessionDays: The field AuthOptions.SessionDays must be between 1 and 365` instead of running with a silent fallback. Product rules that the API and the dashboard share (at most 8 funnel steps, 5 filters per condition and so on) stay constants in code.
- **Your own Kafka.** The services, the migrations and the StarRocks routine loads read one set of settings (`KAFKA_*` in `deploy/local/.env`, `Kafka__*` for the containers): brokers, `plaintext`, `ssl`, `sasl_plaintext` or `sasl_ssl`, SASL `PLAIN`, `SCRAM-SHA-256` or `SCRAM-SHA-512` with a username and password, a CA file and a topic prefix such as `reapdeep.` for a shared cluster (it also prefixes the consumer groups). The migrate step creates the four topics when they are missing (`KAFKA_CREATE_TOPICS=false` only lists them, for clusters where ReapDeep may not create topics) and creates or updates the routine loads from the same settings; it remembers a hash of each job's connection settings in PostgreSQL, so a new password or broker list pauses, alters and resumes the job once, and an unchanged one is left alone. A routine load cannot change its topic, so a new prefix stops the migration with instructions instead of re-reading data. StarRocks must reach the brokers too (`KAFKA_STARROCKS_BROKER_LIST` when it sees them under another address; a private CA is registered with `CREATE FILE` and named in `KAFKA_STARROCKS_SSL_CA_FILE`). `docker compose run --rm migrate kafka-check` tests the settings before a switch: it checks the topics, sends a message and reads it back, and lets StarRocks load it through a temporary routine load. OAUTHBEARER (for example AWS MSK IAM) is not supported.
- **Your own databases.** PostgreSQL TLS comes entirely from the connection string (`SSL Mode=VerifyFull;Root Certificate=/path/ca.crt`); the migration role needs to create tables and functions in the schema, not superuser rights. Migration `0001` seeds a local organization and project with the public key `pk_dev_local`; rotate or delete that key on a real installation. StarRocks takes `STARROCKS_REPLICATION_NUM` (1-5), `STARROCKS_BUCKETS` (1-1024), `STARROCKS_MANAGE_USERS` and `STARROCKS_MANAGE_SETTINGS` for the migrate step; the first two change only new tables (existing tables keep their settings) and the switches skip user/grant and `SET GLOBAL` statements on managed clusters. StarRocks TLS uses MySqlConnector `SslMode` and `SslCa` in its connection strings. Redis TLS is `ssl=true` in its connection string plus `Redis__CaFile` for a private CA.
- **Secrets from files.** Every container environment setting can also be supplied as a file: set `<NAME>_FILE` to a readable file path and leave `<NAME>` unset, for example `ConnectionStrings__Postgres_FILE=/run/secrets/postgres`. This covers the services' `Section__Key` variables such as `ConnectionStrings__Postgres`, `Ai__Providers__deepseek__ApiKey` and `Kafka__SaslPassword`, and the migrate step's `STARROCKS_*_PASSWORD` and `READ_API_KEY`. The file content is used as-is except for trailing CR/LF characters. Setting both the value and its file stops startup with an error naming both keys. This works for the services and for the migrations step. The variables in `deploy/local/.env` are Compose substitutions, not container environment variables; to use files there, set the `*_FILE` setting in the service's `environment:` block as in this example:

```yaml
services:
  query-api:
    environment:
      ConnectionStrings__Postgres_FILE: /run/secrets/postgres_url
    secrets: [postgres_url]
secrets:
  postgres_url:
    file: ./secrets/postgres_url
```

  The containers run as the unprivileged `app` user, so the mounted file must be readable by it. Only names ending in `_FILE` are treated this way; `Kafka__StarRocksSslCaFile` is a normal StarRocks file name and keeps working as before.

### Rotating secrets

| Secret | How to rotate | Restart |
|---|---|---|
| PostgreSQL password | Run `ALTER ROLE reapdeep PASSWORD '...'`, then update `ConnectionStrings__Postgres` or its `_FILE` value. The `postgres` container's `POSTGRES_PASSWORD` only applies on first init; an existing volume keeps the old password. | services that use PostgreSQL |
| StarRocks role passwords | Change the matching `STARROCKS_*_PASSWORD` value or file. The migrate step runs `ALTER USER` every time, so it updates the database roles; update the connection strings too. | query-api, alert-runner and person-worker |
| Redis password | Change `REDIS_PASSWORD` in the Redis configuration and in `ConnectionStrings__Redis` (or its `_FILE`). | Redis and every service that uses Redis |
| Kafka SASL password | Change `Kafka__SaslPassword` or its `_FILE` value and restart the clients. The migrate step compares the stored settings hash and pauses, alters and resumes the routine loads once. | ingestion, person-worker and the next migrate run |
| SMTP password and AI provider key | Change `Alerts__Smtp__Password` or `Ai__Providers__deepseek__ApiKey` (or `Ai__Providers__claude__ApiKey`, `Ai__Providers__openai__ApiKey`), or their `_FILE` values. | query-api and alert-runner |
| Bootstrap admin password | `Auth__BootstrapPassword` is only used when the users table is empty. After the first start, change the password in Settings; changing the setting later has no effect. | none |
| API keys | Create a new key in Settings, update the client, then revoke the old key. | none |
| Recommendation signing secret | Call `POST /api/v1/project/recommendation-secret`; update the store's server-side configuration. | none |
| Alert webhook secret | There is no rotation endpoint; delete and recreate the alert, then update the receiver. | none |

![ReapDeep overview dashboard in Grafana](docs/images/grafana-overview.png)

## Quick start

Requirements: Docker with at least **8 GB of RAM**. The .NET 10 SDK and Node.js 22+ are only needed for development outside Docker.

**Windows (PowerShell):**

```powershell
cd deploy/local
.\run-local.ps1                               # creates .env, starts the data stack, runs a smoke test
docker compose --profile app up -d --build    # ingestion, person worker, query API, recommender, alert runner, dashboard, Grafana, Mailpit
```

**Linux / macOS:**

```bash
cd deploy/local
cp .env.example .env                          # then replace the placeholder passwords
docker compose up -d                          # data stack; wait until the migrate container has exited
./smoke-test.sh                               # writes one event to Kafka and reads it back from StarRocks
docker compose --profile app up -d --build
```

On first start, `.env` is created with random local credentials: the PostgreSQL password, a project read API key (`READ_API_KEY`), the dashboard admin account (`ADMIN_EMAIL`, `ADMIN_PASSWORD`), the passwords of the StarRocks users (read-only for the Query API, jobs for the person worker, operations for the routine load watchdog, alerts for the alert runner) and the Redis password. Missing keys are added to an existing `.env` automatically. The file is git-ignored, and every port is bound to `127.0.0.1`.

| Service | Address |
|---|---|
| Dashboard | http://localhost:3000 (sign in with `ADMIN_EMAIL` / `ADMIN_PASSWORD` from `.env`) |
| Ingestion API | `POST http://localhost:8000/capture` (local project key `pk_dev_local`) |
| Query API | http://localhost:8001 (`Authorization: Bearer <READ_API_KEY>`, or a dashboard session) |
| Recommender | `GET http://localhost:8002/recommend` |
| StarRocks (MySQL protocol) | `localhost:9030`, user `root` |
| PostgreSQL | `localhost:5432`, user `reapdeep`, password in `.env` |
| Grafana (traces, metrics, logs) | http://localhost:3005 |
| Mailpit (alert, invitation and reset emails sent locally) | http://localhost:8026 |
| Kafka | `localhost:9092` (optional web UI at http://localhost:8080 with `--profile tools`) |

### Send an event

```bash
curl -i http://localhost:8000/capture -d '{
  "api_key": "pk_dev_local",
  "batch": [{ "event": "$pageview", "distinct_id": "user_1",
              "properties": { "$current_url": "https://example.com/pricing" } }]
}'
```

### Query it

```bash
READ_API_KEY=$(grep READ_API_KEY .env | cut -d= -f2)
curl http://localhost:8001/api/v1/query/trends \
  -H "Authorization: Bearer $READ_API_KEY" -H "Content-Type: application/json" \
  -d '{ "series": [{ "event": "$pageview", "metric": "unique_users" }], "interval": "day" }'
```

Other endpoints: `POST /api/v1/query/web`, `POST /api/v1/query/heatmap`, `GET`/`PUT /api/v1/project/autocapture`, `GET /api/v1/groups` (`type`, `search`, `cursor`), `GET /api/v1/groups/detail` (`type`, `key`), `DELETE /api/v1/groups` (manager), `GET /api/v1/group-types`, `DELETE /api/v1/group-types/{name}` (manager), `POST /api/v1/group-types/{name}/restore` (manager), `POST /api/v1/query/funnels`, `POST /api/v1/query/funnels/persons`, `/api/v1/cohorts` (CRUD, `preview`, `persons`, `recalculate`), `POST /api/v1/query/retention`, `POST /api/v1/query/paths`, `POST /api/v1/query/lifecycle`, `POST /api/v1/query/rfm`, `POST /api/v1/query/rfm/migration`, `GET /api/v1/persons/{id}/rfm`, `GET`/`PUT /api/v1/project/currency`, `GET /api/v1/persons/{id}/cohorts`, `/api/v1/alerts` (CRUD, `check`, `events`), `GET /api/v1/events`, `GET /api/v1/persons[/{id}]`, `GET /api/v1/metadata`, `GET /healthz`.

### Demo data

```powershell
cd deploy/local
.\demo-data.ps1     # ~50K events from 3,000 visitors over 8 weeks plus a year of purchase history, sent through the ingestion API
```

The seed creates a **Demo Shop** project with a deterministic store scenario: traffic sources, desktop and mobile browsers, product pages, a cart and checkout funnel, synthetic autocapture clicks and rage clicks, sign-ups that merge anonymous history, and returning visitors over the following weeks. Repeat buyers and a group of past customers who bought up to 11 months ago give the RFM segments a realistic spread. It also creates a running A/B test on a `one-page-checkout` flag whose test variant really converts better (a conversion and a revenue-per-visitor experiment), a "Demo Shop overview" dashboard and sample cohorts (Champions, Customers at risk, Window shoppers, Pro plan), plus three alerts created through the Query API (a webhook and a Slack alert that post to `example.com`, and an email alert to `example.com` addresses that the local stack delivers to Mailpit); alerts that already exist by name are left alone. `-Reset` regenerates the project from scratch; the screenshots in this README come from `.\demo-data.ps1 -Reset -Visitors 6000` (~124K events). Pick the project in the top bar and choose "Last 30 days".

![Demo Shop dashboard](docs/images/dashboard.png)

| Funnel with time to convert | Weekly retention |
|---|---|
| ![Funnel](docs/images/funnel.png) | ![Retention](docs/images/retention.png) |

| Paths | Person profile |
|---|---|
| ![Paths](docs/images/paths.png) | ![Person](docs/images/person.png) |

The dashboard opens in a dark theme; the light theme is one click away in the sidebar and uses its own validated color steps: [screenshot](docs/images/dashboard-light.png).

`.\docs-images.ps1` (Node 22+, Chrome and ffmpeg) signs in to the dashboard, finds the Demo Shop objects by name and writes the tour GIF and `flags.png` into `docs/images` (`-Only flags` or `-Only tour` for one of them, `-OutDir` for another folder). Its AI scene writes a real strategy note, so it needs `DEEPSEEK_API_KEY`; with the fake model the scene shows the fake answer.

### Web analytics

![Web analytics on the Demo Shop, last 30 days](docs/images/web-analytics.png)

The Web analytics page (`POST /api/v1/query/web`) is built from `$pageview` events and the columns ingestion already fills: `session_id`, `pathname`, `referring_domain`, `utm_source`/`utm_medium`/`utm_campaign`, `device_type`, `browser` and `os`. It takes the date range, the project's time zone and the usual property and cohort filters, and runs four queries per load through the result cache and the per-request limit of 4 parallel StarRocks queries.

The chart interval can be chosen (hour, day, week or month); without a choice the server picks it from the range length.

- **Visitors** are unique persons (anonymous and identified ids merged) with a pageview; **pageviews** count `$pageview` events.
- A **session** is the SDK's `$session_id` (30 minutes of inactivity, 24 hours at most) with at least one pageview. A **bounce** is a session with exactly one pageview, and the **session duration** runs from the session's first to its last event of any kind. Every tile is compared with the previous period of the same length; a session belongs to the period in which it started.
- Entry page, referrer, UTM values and device are taken from each session's first pageview, so later internal pages do not count as sources. A missing referrer counts as direct, and so does a referrer from the page's own host (a new session after 30 minutes of inactivity), so the site does not appear as its own traffic source. Each table shows the top 10 values (`limit` up to 100) with sessions, visitors, bounce rate and average duration. The chart takes chart notes and the view can be saved as an insight with a CSV export.
- On the Demo Shop (about 64K events in total) a load takes 70 ms for 7 days, 90 ms for 30 days and 230-410 ms for 180-365 days without the cache; the slowest of the four queries is the session breakdown.

### Heatmaps

The Heatmaps tab (`POST /api/v1/query/heatmap`) shows where people clicked on one page. Load the optional autocapture script, enable autocapture in Settings, and pick a page from the pages list. The request takes a date range, an optional exact `pathname` (missing means pages only), `$autocapture` clicks or `$rageclick`, a viewport (`all`, `desktop` 1024+, `tablet` 768-1023, `mobile` below 768) and event-property filters. The response has density bins (50 x-bins, 20 px y-bins, up to 5,000 bins), the top 20 selectors by clicks and visitors, the top 50 pages and `max_y`. Only click rows count for autocapture points and elements.

The screen draws a small canvas at bin resolution and scales it over an iframe of `https://<host><pathname>`; the base URL can be edited and is remembered per project. Pages that block embedding show a blank frame, and the density map still works. The iframe is sandboxed with `allow-scripts` only, so the framed page runs with an opaque origin. Selector-based actions are not part of this release: use a Trends filter on `$el_selector`.

### Country

Ingestion looks up the raw client IP with the [DB-IP Lite](https://db-ip.com) country database and stores the ISO 3166-1 alpha-2 code as `$country_code` in the event properties. The stored `ip` column is still anonymized by the project setting; private, invalid and `ZZ` addresses get no country. A client-supplied two-letter `$country_code` is kept.

The code works in trends, funnels, cohorts and filters through the normal property mapping, in the root-cause scan, and as the **Countries** view of the Web analytics page. The Events page shows it with the other properties, and the dashboard metadata suggests it as `$country_code`.

The lookup uses the event `properties` JSON rather than a new `events` column: the schema and the `events_from_kafka` Routine Load stay unchanged, and the flat JSON setting already keeps frequent keys cheap. The database is not committed; run `deploy/local/geoip-download.ps1` (or let `run-local.ps1` run it when the file is missing). The file is read from `GeoIp__DatabasePath` and reloaded when it changes (`GeoIp__ReloadSeconds`, 300 s by default). The local compose mounts `deploy/local/geoip` read-only at `/geoip`.

- **Retention:** cohorts are formed from the first time a person did the start event in the selected range, daily or weekly. Each cell is the share of the cohort that did the return event in that period; periods that have not happened yet are empty, and the average row is weighted by cohort size.
- **Paths:** each person's first start event in the range, followed by their next events within a window (30 min to 1 day), with repeats in a row collapsed and `$pageview` split by page. The result has the top events per step and the most common full paths.

### Trend metrics and formulas

![Revenue per buyer with the previous period and a chart note on the day a newsletter was sent](docs/images/trends.png)

A trend series counts events, counts unique persons, or aggregates a numeric event property (sum, average, median, 90th percentile, minimum, maximum), for example the daily sum of `amount` on `purchase`. Series are named A, B, C... and a formula combines them with `+ - * /` and parentheses: `A / B` with A = sum of `amount` and B = unique buyers is revenue per buyer. Formulas are evaluated per bucket and on the period totals (so unique-user totals stay correct), per breakdown value, and division by zero gives 0. "Compare to previous period" runs every series over the preceding range of the same length and draws it as a dashed line; the tiles show the change in percent.

**Actions** name a group of events (`/api/v1/actions`, managed on the Events tab), for example `Checkout` = `add_to_cart` or `begin_checkout`. A trend series, funnel step, retention start or return event, path start, lifecycle activity or cohort event condition can use `{"action": "Checkout"}` instead of an event (the editors suggest it as `action:Checkout`); the Query API looks the action up on every request, so editing it changes every insight that uses it within the 45-second result cache. Alerts follow their saved trend, so they use the same actions.

**Chart notes** mark a day on trend, web analytics and experiment result charts and dashboard tiles (`/api/v1/annotations`, a day and up to 300 characters, any member can add them on the Trends or Web analytics tab): the day gets a dashed line and the note appears in the tooltip, so a spike can be read next to "campaign launched".

**CSV export:** trends, funnels, retention, paths, lifecycle, RFM, stickiness and web analytics have a download button in the save bar, and experiment results have one in their card. The file holds what the chart shows (one column per series for trends, one row per step and breakdown for funnels); values a spreadsheet would read as a formula are prefixed with `'`.

### Lifecycle and RFM

| RFM segments | Weekly lifecycle |
|---|---|
| ![RFM](docs/images/rfm.png) | ![Lifecycle](docs/images/lifecycle.png) |

- **Lifecycle:** for each day, week or month, active persons are *new* (first activity after N days without any; 90 by default, up to 365), *returning* (also active in the previous period) or *resurrecting* (back after at least one inactive period); *dormant* persons were active in the previous period but not in this one and are drawn below the axis. Activity is any event, or one event such as `purchase`.
- **RFM:** every person who bought in the last 90, 180 or 365 days gets 1-5 scores for recency, frequency (distinct `order_id`s) and monetary value (sum of `amount`). Scores are rank percentiles, so customers with the same number of orders share a score. The recency and frequency scores map to the 11 standard segments, from Champions to Lost, and each segment shows its customers, average recency, orders, value and share of revenue. A project can set a base currency and rates in Settings: when it does, purchase and refund amounts are converted before they are summed (`1 unit of the currency = rate × base currency`, `UPPER(TRIM(currency))`); a missing currency is the base currency, and a currency with no rate counts as 0 revenue and is listed as unconverted. The same conversion applies to the experiment `revenue` metric; trend `sum` and alert root-cause `sum` stay raw because they aggregate arbitrary numeric properties.
- **Segment movement:** pick a segment to see where today's members were N days ago (7, 30 or 90) and where that segment's members of N days ago are now, including "not a customer then" and "no purchase in the window now". The person profile shows each customer's segment, scores, days since the last purchase, orders and spend.
- **Segments as cohorts:** one click saves a segment as a dynamic cohort with an `rfm_segment` condition. The cohort job recalculates it like any other cohort, so a segment can filter or break down every analysis, for example a funnel of "Customers at risk". Both analyses merge anonymous and identified IDs before counting.

### Funnel correlation

Under a funnel, "What sets converters apart" (`POST /api/v1/query/funnels/correlation`, same body as the funnel) lists the other events that were clearly more common among the persons who converted, and those more common among the persons who dropped off. Each event shows the share of both groups that did it and a smoothed odds ratio; only events done by at least 3 persons and with odds of at least 1.25× either way are listed. A second table compares one event property's values (`POST /api/v1/query/funnels/correlation/property`, `event` and `property`) with shares, odds and a two-proportion p-value. Both correlations honour the funnel's `sampling` (the threshold and p-values use the sampled counts, while the returned counts are scaled back) but cover all breakdown values; the card says so when a breakdown or sampling is set. It shows association, not cause.

### Stickiness

The Stickiness tab (`POST /api/v1/query/stickiness`) counts, for an event or an action, how many different days or weeks each person did it in the date range, and shows how many persons fall in each count with the average and the share of regulars (active in at least half of the periods). Persons are merged across their ids, like everywhere else. The view can be saved as an insight and exported as CSV.

### Alerts

![An alert being edited: a daily threshold on a saved trend, sent by email, above the list of webhook, email and Slack alerts](docs/images/alerts.png)

An alert watches a saved trend, funnel, RFM or web analytics analysis over the last hour, day or week: *above* or *below* a value, or a *growth* or *drop* of at least N% against the window before. A trend alert follows the trend's first series, or its formula when there is one; a funnel alert follows the funnel's overall conversion; an RFM alert follows the customer count or revenue of one segment, is checked daily and supports above/below only; a web alert follows visitors, pageviews, sessions, bounce rate or average session duration from the saved view's filters. The alert runner checks hourly-window alerts every 10 minutes, daily ones every hour and weekly ones every 6 hours (instances claim alerts with `FOR UPDATE SKIP LOCKED`), and "Check now" runs one on demand.

An alert notifies one channel: a webhook, a Slack incoming webhook (a short text message) or up to 10 email addresses over SMTP (`Alerts__Smtp__Host`, `Port`, `From`, `Username`, `Password`, `EnableSsl`; the local stack sends to Mailpit). A notification goes out only when an alert starts or stops firing; a webhook gets a JSON body (`state`, `value`, `previous_value`, `message`, the insight) and an `X-ReapDeep-Signature: sha256=<HMAC-SHA256(secret, body)>` header; the secret is shown when the alert is created. Each event and the outcome of its delivery are kept in the alert's history. Deliveries are queued in PostgreSQL before they are sent: a network error, a timeout, `408`, `429` or `5xx` (for e-mail, a connection error or a temporary `4xx` SMTP reply) is retried after 1, 5 and 15 minutes, 1 hour and 3 hours (six attempts in all), while other answers fail at once. Every attempt carries `X-ReapDeep-Delivery` (the same id on each retry, so receivers can drop duplicates) and `X-ReapDeep-Attempt`, and the body and signature do not change between attempts. Webhook URLs that resolve to private, loopback or link-local addresses are refused, and the check is repeated on the connection itself so DNS rebinding cannot bypass it; the local compose file sets `Alerts__AllowPrivateWebhooks=true` so tests can use a receiver on the host. A delivery that failed for good can be sent again from the alert's history ("Retry", `POST /api/v1/alerts/{id}/events/{eventId}/retry`): one more attempt with the same delivery id and body, to the alert's current destination. "Send test" in the alert editor (`POST /api/v1/alerts/test`) sends a sample notification with `state: "test"` to the channel being edited, through the same URL and address checks, without changing the alert or its history; a saved webhook alert signs it with its own secret. Only owners and admins manage alerts.

### Destinations

A project can send its events to up to five destinations. Streaming destinations (`webhook` and `kafka`) start from events ingested after the destination is created; there is no backfill. A new streaming destination starts reading at the first retained event whose broker timestamp is at or after the destination creation time minus a five-second safety margin and skips events whose `inserted_at` (the ingestion server time, not the client timestamp) is before the destination creation time. This avoids both replaying the whole retained topic and the gap a `latest` offset reset would leave between creation and the first worker reconcile. Each destination has its own Kafka consumer group and commits source offsets only after its batch was delivered, so delivery is at-least-once. Webhook batches are at most 500 events, 1 MB or 5 seconds; the body is `{"destination_id": 7, "delivery_id": "7:2:99", "events": [...]}` with the raw event JSON. `X-ReapDeep-Signature` is `sha256=<HMAC-SHA256(secret, body)>`, `X-ReapDeep-Delivery` is stable across retries, and `X-ReapDeep-Attempt` counts them. Kafka destinations produce one message per event with the `distinct_id` as key and the event JSON as value. Unparsable messages on the shared `events` topic are skipped with a throttled warning; they cannot belong to a known project. A destination that keeps rejecting an event (a permanent 4xx or an hour of transient failures) becomes `failing` and stops; fix the receiver and resume, or delete and recreate it.

S3 destinations export every UTC day after `now >= day+1 02:00 UTC` (configurable grace) and can backfill 0-30 days from the creation day. The file is gzip NDJSON at `{prefix}/project={project_id}/date=YYYY-MM-DD/events.ndjson.gz`; each row has `event`, `event_id`, `timestamp`, `distinct_id`, `person` (the standard `COALESCE` person key), `session_id`, `ip`, `lib`, `lib_version`, `item_id` and `properties` (the JSON object). The customer bucket is never created by ReapDeep. `POST /api/v1/destinations/{id}/exports/{day}` re-runs one day, including today. The export file is NDJSON rather than Parquet because the Parquet.Net AOT build produced `IL3053`/`IL2104` warnings; the fallback was chosen to keep the worker Native AOT clean. Secret values are encrypted at rest with AES-GCM; `DESTINATIONS_ENCRYPTION_KEY` (base64, 32 bytes, `_FILE` supported) must be the same for the Query API and the person worker. Webhook signing secrets are shown once on create or rotate. ClickHouse and BigQuery destinations sync two tables, `{table_prefix}events` and `{table_prefix}persons`; `table_prefix` defaults to `reapdeep_`. Events use the S3 columns plus `project_id`, with `properties` stored as a JSON string; persons come from PostgreSQL and include `distinct_ids`. ReapDeep creates its tables and staging tables but never creates the ClickHouse database or BigQuery dataset. ClickHouse uses the HTTP interface and replaces the day partition from a staging table; BigQuery loads NDJSON into a staging table and replaces the day with a delete followed by an insert (the emulator does not emulate BigQuery partition decorators). Persons sync after a successful day export when `persons_synced_at` is null or older than 24 hours, and after every manual export. Person deletion and project deletion remove ReapDeep's copy but do not propagate to a destination; data already delivered is the customer's responsibility. Late or backdated events require a manual re-run of that UTC day. Schema changes require dropping and recreating the tables. Streaming destinations cannot recover events older than Kafka retention (7 days locally). One person-worker replica is the tested setup; with several replicas the same consumer group splits the partitions, but the day export job assumes the lease prevents duplicate work.

### Notifications

The bell in the top bar collects what happened in the project: an alert that fires, resolves or cannot be checked, a stopped experiment whose results are ready, and a scheduled strategy note that is ready. Each entry links to its page, unread entries are marked per user and opening the bell marks them read (`GET /api/v1/notifications`, `POST /api/v1/notifications/read`). Each user can switch kinds off in the bell's Notification preferences (`GET`/`PUT /api/v1/notifications/preferences`); muted kinds are hidden from the list and the unread count. The last 200 per project are kept. This works without any e-mail setup; webhooks, Slack and e-mail stay available on top.

### Data quality and sensitive data

The Events tab has a data-quality section. It reports similar event names (same normalized name, close spelling or known synonyms), properties seen with more than one type, and definitions without a description. Descriptions are stored on the definitions (`PUT /api/v1/definitions/events/{name}/description`, `PUT /api/v1/definitions/properties/{scope}/{name}/description`) and are returned by `GET /api/v1/metadata`. The schema report (`GET /api/v1/data-quality/schema`) is computed from PostgreSQL definitions seen in the last 90 days and never reads StarRocks or property values. `POST /api/v1/ai/schema-suggestions` can suggest descriptions and merge notes with the existing `insight_explain` feature; only event and property names are sent to the model.

When the project setting `sensitive_data_scan` is on (default), ingestion checks incoming event string properties and `$set` / `$set_once` person properties for e-mail addresses, phone numbers, Turkish national ids (TCKN checksum), and card numbers (Luhn). Findings store only the scope, property name, kind, an example event name and a count (counted at most once per hour per ingestion instance); no property value is stored, logged, returned or sent to AI. Detection does not change the event: events are stored as sent, so sensitive values must be removed at the source. A new `(property, kind)` pair adds one in-app notification (kind `sensitive_data`) until it is dismissed; findings are listed at `GET /api/v1/data-quality/sensitive` and dismissed with `DELETE /api/v1/data-quality/sensitive/{id}`. Owners and admins can turn the check off in Settings; ingestion picks the change up within 30 seconds. Turning it off does not delete existing findings or remove values.

### Feature flags

A flag has a key (letters, digits, `-`, `_`), an on/off switch, a rollout percentage, optional person property conditions and either no variants (the value is `true` or `false`) or 2-10 variants whose percentages add up to 100. Owners and admins manage flags on the *Feature flags* tab or through `/api/v1/flags` (`GET`, `POST`, `PUT /{id}`, `DELETE /{id}`); members and read keys can list them. A flag's key cannot be changed and is unique per project.

The Recommender serves `GET /flags?api_key=pk_...&identity=<id>&properties=<JSON object>` from memory: it reloads the enabled flags from PostgreSQL when they change (every 5 s by default, `Recommender__FlagRefreshSeconds`) and never queries a database per request. The answer lists every enabled flag of the project:

```json
{ "flags": { "new-checkout": "test", "free-shipping-banner": true, "pro-dashboard": false } }
```

![Editing a flag that reaches half of the 'Customers at risk' cohort, except persons on the pro plan; the one-page checkout flag below is locked by its running experiment](docs/images/flags.png)

- **Assignment:** a visitor is in the rollout when `SHA-256("{key}.{salt}.r.{identity}")` mod 10,000 is below the rollout x 100, and gets the variant whose cumulative range holds `SHA-256("{key}.{salt}.v.{identity}")` mod 10,000. Nothing is stored: the same identity always gets the same answer, raising the rollout keeps everyone who was already in, and each flag has its own random salt so assignments of different flags are independent.
- **Identity:** the SDK sends the first anonymous id it stored in the browser. It does not change on `identify()` or `reset()`, so a visitor keeps the variant after signing in; a different browser or device is a different identity.
- **Targeting:** all conditions must match the `properties` sent with the request (`eq`, `neq`, `in`, `not_in`, `contains`, `not_contains`, `gt`, `gte`, `lt`, `lte`, `is_set`, `is_not_set`; text comparisons ignore case, numbers compare as numbers). The SDK sends the person properties given to `identify()` and any passed to `loadFlags()`, for example `rd.loadFlags({ plan: 'pro' })`; stored person properties are not looked up, so targeting is not a security boundary.
- **Cohorts:** a condition `{"property": "$cohort", "op": "in_cohort", "value": <cohort id>}` (or `not_in_cohort`) matches when the identity is one of the cohort's distinct ids. The person worker copies the members of every cohort used by an enabled flag into PostgreSQL after each recalculation (within 15 s, up to 100,000 distinct ids; a larger cohort counts as empty and the worker logs a warning), and the Recommender keeps them in memory. Membership follows the cohort's refresh schedule, not each event. The .NET server SDK cannot see members and treats everyone as outside the cohort.
- **Off flags:** a disabled flag is left out of the answer, so `getFlag()` returns `undefined`; a visitor outside the rollout or the conditions gets `false`.
- **Exposure:** `getFlag()` and `isEnabled()` send `$feature_flag_called` with `$feature_flag` (key) and `$feature_flag_response` (variant, `true` or `false`) the first time each flag value is read on a page, so experiments can be analyzed from events.

```js
const rd = init('pk_...', { apiHost: 'https://ingest.example.com', recommendHost: 'https://reco.example.com' })
await rd.loadFlags({ plan: 'pro' })
if (rd.getFlag('new-checkout') === 'test') showNewCheckout()
if (rd.isEnabled('free-shipping-banner')) showBanner()
```

### Experiments

An experiment ties a multivariate flag to a goal and a date range. Owners and admins manage experiments on the *Experiments* tab or through `/api/v1/experiments` (`GET`, `POST`, `PUT /{id}`, `DELETE /{id}`, `POST /{id}/start`, `POST /{id}/stop`); members and read keys can list them and read `GET /api/v1/experiments/{id}/results`.

```json
{ "name": "One-page checkout", "flag_id": 12, "control_variant": "control", "start_date": "2026-11-01",
  "metric": { "kind": "conversion", "event": "purchase", "window_seconds": 86400 } }
```

- **Goals:** `conversion` (did the person do `event` after the first exposure, optionally within `window_seconds`), `funnel` (2-8 ordered `steps` after the first exposure, completed within `window_seconds`, 7 days by default) and `revenue` (sum of the numeric `property` of `event` per person; persons who did not buy count as 0; amounts convert to the project base currency when one is set). Every goal can filter its events by event properties (at most five filters). Up to three **secondary metrics** can be added; each is compared with the same control using the same method.
- **Sample size:** the Experiments page has a calculator. Enter a baseline conversion rate, the relative lift to detect, alpha, power and the number of variants; it returns the persons each variant needs (`POST /api/v1/experiments/sample-size`, the two-proportion sample-size formula).
- **Exposure:** a person enters the variant of their first `$feature_flag_called` event for the flag inside the experiment's dates; persons are merged identities, so an anonymous exposure followed by sign-in and purchase counts once. Responses that are not a variant (`false`, `true`) are ignored, and persons who saw more than one variant are left out and reported as excluded.
- **Statistics:** each variant is compared with the control (the first variant unless chosen): a pooled two-proportion z-test for conversion and funnel goals, Welch's t-test for revenue, two-sided p-values, 95% confidence intervals for the absolute difference and for the relative lift (delta method), significant when p < 0.05. A chi-square goodness-of-fit test compares exposed persons with the flag's percentages and warns about a sample ratio mismatch when p < 0.001. The distributions are implemented in C# and unit tested against scipy reference values.
- **Analysis:** every experiment stores `analysis` (`mode` = `fixed` or `sequential`, `correction` = `none`, `holm` or `bh`, `minimum_effect` = the relative effect the sequential test is tuned to detect, default 10%). The defaults are fixed-horizon and no correction. Sequential mode replaces the p-value with an always-valid mSPRT p-value and the difference interval with a confidence sequence, so looking at the results repeatedly stays valid. Holm and Benjamini-Hochberg adjust the p-values across the primary metric's variants and across all secondary comparisons; the displayed p-value and the significant flag use the adjusted value. Bayesian fields are always shown too: beta-binomial posteriors for conversion/funnel and normal posteriors for revenue, with the chance to beat the control, the chance to be best and a 95% credible interval for the difference.
- **Chart:** the result screen also plots the primary metric cumulatively by each person's first exposure date (day for ranges up to 92 days, week otherwise), one line per variant, with the same chart notes as the other time charts. Conversion and funnel lines show percentages; revenue shows the mean per person.
- **Lifecycle:** `draft` -> `running` (start; the start date defaults to now) -> `stopped` (the end date becomes now). While an experiment runs, its flag's variants and percentages cannot change (`409`) and neither the flag nor the experiment can be deleted; on/off, rollout and targeting can still change. Flag responses carry `locked_by_experiment` (the running experiment's name, or null), and the flag editor shows the lock and disables the variant fields. Results are cached like other analyses (`Cache-Control: no-cache` skips the cache).

![Experiment results: conversion per variant, difference and relative lift with 95% confidence intervals, p-value and the sample ratio check](docs/images/experiment-results.png)

### AI insights

![AI insights: a question in Turkish turned into a funnel, the weekly schedule and a strategy note written by DeepSeek from the demo data](docs/images/ai-insights.png)

ReapDeep can ask a language model to read its results. Providers are named profiles in `Ai:Providers` and the default is `Ai:DefaultProvider` in `appsettings.json`; the local stack sets `AI_PROVIDER` to a profile name (`fake`, `deepseek`, `claude`, `openai` or `ollama`) and supplies `DEEPSEEK_API_KEY`, `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `OLLAMA_ENABLED` and `OLLAMA_MODEL` in `deploy/local/.env`. The shipped profiles are DeepSeek (`openai` kind, `deepseek-flash` with `reasoning_effort` low), Claude (`anthropic` kind, `claude-opus-5-5`), OpenAI (`gpt-4o-mini`), a local Ollama profile (host Ollama through `host.docker.internal`) and the offline `fake` model; model, URL, output limit, effort and USD list prices live in `appsettings.json`. A profile is available when it is enabled and either needs no key (`fake`, `ollama`) or has a non-blank key; invalid profiles or an unknown default stop startup. An answer that reaches the profile's `MaxOutputTokens` is reported as cut off. Without an available profile, AI answers `503` mentioning the provider profiles.

AI is switched per customer organization in two layers, and a feature works only when both allow it. Platform administrators (the e-mail addresses in `Platform__AdminEmails`, a server setting a customer cannot change) open the Platform tab, see every organization, turn AI on for it and choose which of the four features it may use (`/api/v1/platform/organizations`). Inside that allowance, the organization's owners and admins switch AI and each feature on or off for all of their projects in Settings → AI features (`/api/v1/organization/ai`). Organization managers also choose the provider profile (or Platform default) in Settings; a profile that later becomes unavailable falls back to the default with a logged warning. Platform admins can set the same `provider` field and the before/after audit includes it. AI is off for an organization until the platform turns it on; buttons of features that are off are not shown. Addresses in `Platform__ViewerEmails` get read-only access to the Platform tab, and every platform change is logged with who made it and the settings before and after (`GET /api/v1/platform/audit`, shown under Recent changes).

![The Platform tab: AI access and features per customer organization, with the log of platform changes](docs/images/platform.png)

- **Explain:** experiments, trends, funnels and retention have an "Explain" card (`POST /api/v1/experiments/{id}/explain`, `POST /api/v1/ai/explain`). For experiments, the decision (ship, stop, keep running, no clear difference, investigate) comes from fixed rules on ReapDeep's own statistics: a sample ratio warning means investigate, fewer than 100 persons in a variant means keep running, a variant whose 95% interval is above zero ships, and so on. The model only explains that decision and its numbers, and suggests follow-up experiments.
![An A/B test read by the model: the rule-based ship decision, the numbers it rests on, caveats and follow-up experiments](docs/images/experiment-ai.png)

- **Ask a question** (AI insights tab, `POST /api/v1/ai/query`): a question in any language becomes a trend or funnel request that opens in its tab. The model writes the request JSON, never SQL; ReapDeep checks that every event exists in the project and then runs the request through the same validated query builder as the editors.
- **Dashboard draft** (Dashboards tab, `POST /api/v1/ai/dashboard`): a request becomes a proposed dashboard with 2-8 trends, funnels or retention insights. ReapDeep checks the event, action and property names, runs every insight through the same validation as the query endpoints, drops invalid suggestions with a warning, and returns the saved editor shape. Nothing is saved until the user confirms: `POST /api/v1/dashboards/from-draft` re-validates the included insights and creates the insights, the dashboard and its items in one PostgreSQL transaction. Dates are not stored; the dashboard range applies to every tile.
- **Cohort from a sentence** (cohort editor, `POST /api/v1/ai/cohort`): a sentence becomes a cohort name and definition. ReapDeep checks the definition against the project's event, action, property and RFM metadata and the supported filter operators; it saves nothing and runs no count. The editor fills the generated rules and the normal preview/save buttons take over.
- **Experiment design** (`POST /api/v1/ai/experiment-design`): a hypothesis becomes a funnel entry/goal, up to three secondary events and a rationale. ReapDeep validates the events, then runs the existing funnel and two-proportion sample-size code over the last 28 complete days; baseline rate, daily traffic, sample size and estimated duration come from that code, never from the model. The experiment editor shows the numbers and can copy the design into a new draft.
- **Follow-ups** (same AI insights tab and endpoint): the first question starts a conversation. Later questions send the previous kind and definition plus up to five earlier questions as `context`; the server stores nothing. The context query must be at most 8 KB and must itself be valid (`400 ai.context_too_large` / `400 ai.invalid_context`). The model returns a full new definition, not a diff; comparisons, intervals, breakdowns and filters are expressed in the normal trend/funnel request. The result is validated by the same query rules as the editors before it is returned (`422 ai.invalid_query`), and then runs inline in the transcript and can still be opened in Trends or Funnels. "New conversation" clears the transcript; switching project does the same, and nothing is kept in the browser.
- **Strategy note** (`POST /api/v1/ai/digest` on request, or on a schedule): traffic, sources, devices, RFM segments, recommendation performance and experiments become a short note with up to three experiment ideas. "Create draft experiment" makes a disabled 50/50 flag and a draft experiment on the suggested goal event; nothing reaches the site until someone enables and starts it. Every note is kept with the project (the last 50, `GET /api/v1/ai/notes`). Owners and admins can schedule it (`PUT /api/v1/ai/schedule`): every day (about the day before), once a week on a chosen weekday (the last 7 days) or once a month on a chosen day (the previous month), at a chosen hour in the project's time zone, optionally e-mailed to a list of addresses. The alert runner writes scheduled notes; without SMTP they stay in the app. Calls to the model are retried twice on rate limits, server errors and network failures (honoring `Retry-After`); a scheduled note that still fails is tried again every 15 minutes up to three times, and then the bell reports it and the schedule moves on to the next period.

What leaves ReapDeep is aggregated: counts, rates, statistics and event, property and segment names, never a person, a distinct id or a property value of a person. Event names and labels come from visitors, so the prompt marks everything in the data as data and tells the model not to follow instructions found in it; strings are shortened and control characters removed, and the model can only produce text or a query that ReapDeep validates. Answers are cached for 24 hours by what the model would see, and each project can make 200 model calls a day (`Ai__DailyCallsPerProject`). Calls, failed calls, cache hits, input/cached-input/output tokens and an estimated cost in USD are recorded per project, day, task, provider and model (PostgreSQL `ai_usage_tasks`), exported as OpenTelemetry metrics on the `ReapDeep` meter and summarized by `GET /api/v1/organization/ai/usage?days=30`; the Settings AI card shows the last 30 days by task and a totals row. Costs are estimated from the profile list prices (for DeepSeek, peak rates); it is not a bill. The evaluation set for `/ai/query` is `tools/ReapDeep.AiEval` with `deploy/local/ai-eval.ps1 [-Provider deepseek]`: it creates a fresh project, ingests the fixed test schema, runs 30 scored cases and writes `deploy/local/ai-eval-report-*.md` (git-ignored; not part of CI).

### Cohorts

![Cohort](docs/images/cohort.png)

A dynamic cohort is a set of OR'ed groups of AND'ed conditions: *did event or action X at least / at most / exactly N times in the last D days* (optionally where an event property matches), *did not do event or action Y in the last D days*, or *person property matches*. Windows are 1-90 days. *RFM segment is one of ...* turns RFM segments into a condition (see above). *Dropped after step N* or *reached step N* of a funnel (2-8 steps, a conversion window and a look-back of 1-90 days) keeps a funnel's drop-offs as a cohort that updates itself; each funnel step can also filter on event properties, for example only buys where `plan` is `pro`. The funnel editor lets each step take its own event-property filters, and "Save as dynamic cohort" keeps them; funnel-wide event filters are added to every step, while person or cohort filters (and funnel actions) still require a fixed list. A dynamic funnel cohort always uses all persons and ignores the breakdown and sampling. A static cohort is a list of person ids or distinct_ids, pasted or loaded from a CSV.

| A funnel drop-off, saved as a fixed or dynamic cohort | The resulting cohort with its funnel condition |
|---|---|
| ![Funnel drop-off](docs/images/funnel-dropoff.png) | ![Funnel cohort](docs/images/cohort-funnel.png) |

- **Materialized membership:** the person worker evaluates the rules in StarRocks and writes the members to `cohort_members` (every distinct_id of each person, so anonymous history counts for the merged person). Cohorts refresh hourly by default; the editor shows a live count computed on the fly.
- **Historical membership:** a cohort filter can set `as_of` (a date). It then uses the daily snapshot in `cohort_members_history` from that day instead of current membership. The worker writes one snapshot per cohort and day; snapshots start when the feature is deployed and a missing day matches nobody. Snapshots older than `Cohorts:HistoryRetentionDays` (365 by default, `0` keeps them forever) are removed daily. This is a fixed-date view, not membership per event bucket.
- **Cheap to use in analyses:** `cohort_members` is keyed by `(project_id, distinct_id)` in the same colocate group as `events`, so a cohort filter (`{"scope":"cohort","property":"<id>","op":"in" | "not_in"}`) is a bucket-local semi or anti join on the events table. Trends and funnels can also break down by up to 5 cohorts.
- **Consistent versions:** each refresh writes a new version and switches to it atomically; the previous version is kept for 60 s so queries already running are not affected.
- **Membership lookup:** `GET /api/v1/persons/{id}/cohorts` (read key) returns the calculated cohorts a person is in. `{id}` is a person id or any of the person's distinct_ids, including an earlier anonymous one, so a site can ask with its own user id and personalize the page or target a campaign. `GET /api/v1/cohorts/{id}/persons` lists the members page by page.
- **Privacy:** deletion requests also remove the person from every cohort, and refreshes never run at the same time as a deletion batch of the same project.
- **Safe deletion:** a cohort used by a feature flag cannot be deleted (`409` naming the flags); remove the cohort condition or the flag first, so a flag never silently loses its targeting.

### Catalog and recommendations

![Catalog: model status, offline hit rate and live click rate per model and placement](docs/images/catalog.png)

The commerce contract is small: `product_viewed`, `add_to_cart` and `purchase` events with `properties.item_id` (one `purchase` per item, linked by `order_id`; the SDK's `trackPurchase` does that). A `refund` event with the same `order_id` and a positive `amount` lowers the customer's spend in RFM; it never counts as an order or as the last purchase. The catalog lives in PostgreSQL and is written with `PUT /api/v1/items` by an owner or admin, a CSV upload in the dashboard, or a `catalog_write` API key (`ck_...`), which can only reach the catalog endpoints. Item `url` and `image_url` must be `http(s)` addresses or paths starting with `/`, so a `javascript:` link can reach neither the dashboard nor a store that renders recommendations.

| Model | Signal | Window |
|---|---|---|
| `popular` | sum of each person's strongest interaction per item (view 1, cart 3, purchase 5) | 30 days |
| `trending` | last 7 days against the expected share from the 21 days before | 28 days |
| `co_viewed` | cosine similarity of items in the same person's 50 most recent items, shrunk for small counts: `co / (sqrt(n_a * n_b) + 5)` | 30 days |
| `bought_together` | the same, purchases only | 90 days |
| `co_viewed_weighted` | like `co_viewed`, but each pair counts the product of both interactions (view 1, cart 3, purchase 5) | 30 days |
| `co_viewed_session` | like `co_viewed`, but only items seen in the same session (`$session_id`) | 30 days |

Interactions are counted per `distinct_id` first and then merged per person, so a product viewed before signing in still counts for the signed-in person. The person worker refreshes each project hourly (every minute locally) and keeps 50 candidates per item and 200 for the global lists. The Recommender filters them at request time (in stock, category, not the item itself) and fills short item-based lists with popular items of the same category, marking each item's `source`. Two request options change the list without a new model: `max_per_category=N` keeps at most N items of one category (also for `for_you`), and `fallback=content` fills short item-based lists first with items of the same category ranked by shared title words and similar price (`source: content`), which helps new items that have no interactions yet.

```bash
curl "http://localhost:8002/recommend?api_key=pk_demo_shop&model=co_viewed&item_id=linen-shirt&limit=5"
```

Quality is measured on demand (`POST /api/v1/recommendations/evaluate`, the Catalog tab's "Measure now"): the models are trained on the 30 days before the last week, and for each person the second item they touched last week counts as a hit if it was in the top 10 for their first. On the demo data (`-Visitors 6000`) co_viewed reaches a 23.9% hit rate against 22.5% for the popular baseline; the demo browsing is strongly popularity-driven, so the gap is small and depends on the generated sample. The variants score 19.6% (weighted: it favors items people buy, while the test predicts the next item they look at) and 23.9% (session: the generated visitors browse in one session, so it matches co_viewed). An offline score only says whether a model predicts browsing; which one sells more is a question for a live test.

#### Choosing a model with an experiment

The variants exist to be compared on real traffic, with the feature flag and experiment features. Create a multivariate flag whose variant keys are model names (for example `co_viewed` and `co_viewed_weighted`), let the page ask the flag which model to use, and report the model in the recommendation events:

```js
await rd.loadFlags()
const model = rd.getFlag('similar-model') || 'co_viewed'
const items = await rd.recommend({ model, itemId: 'linen-shirt', limit: 8, maxPerCategory: 3 })
rd.trackRecommendationShown({ model, placement: 'product_page', sourceItemId: 'linen-shirt' }, items.map((i) => i.item_id))
```

An experiment on that flag with `purchase` (or `recommendation_clicked`) as the goal then compares the variants with a confidence interval and a sample-ratio check, and the Catalog tab's live performance shows the click rate of each model side by side. When a winner is clear, roll it out to 100% in the flag; no deployment is needed.

Live performance comes from the site itself: the SDK's `trackRecommendationShown` and `trackRecommendationClicked` send `recommendation_shown` and `recommendation_clicked` events with the model and the placement, and `GET /api/v1/recommendations/performance?days=7|30|90` (read key; the Catalog tab's "Live performance") returns impressions, clicks, click rate and purchases per model and placement. A purchase counts when the same person buys the clicked item within 7 days of the click. The demo shop sends both events: similar items on product pages are clicked 23.4% of the time and popular items on the home page 11.3% (last 30 days).

The recommendation tables hold aggregates over many people, not personal data. A deleted person's interactions drop out at the next refresh.

#### Personalized recommendations

`for_you` recommends from a person's own history: each item they touched in the last 90 days (their 30 most recent, plus every purchase) adds its `co_viewed` and `bought_together` neighbors, weighted by the interaction (view 1, cart 3, purchase 5) and halved every 14 days. Purchased items are never recommended; items the person only viewed can come back. Short lists are filled with popular items (`source: popular`).

The person worker writes each person's history to PostgreSQL (`person_item_history`) in the same refresh as the models, and the Recommender reads one row per request: the `distinct_id` is resolved to its person first, so an anonymous visit before sign-in counts too. A deletion request removes the person's history at once.

A public key alone must not reveal what someone looked at, so the request carries a signature made with the project's recommendation secret (Settings, owners and admins; `POST /api/v1/project/recommendation-secret` creates or rotates it). The secret stays on the store's server:

```
signature = hex(HMAC-SHA256(recommendation_secret, "{distinct_id}.{expires}"))
GET /recommend?api_key=pk_...&model=for_you&distinct_id=customer-42&expires=1793430000&signature=...
```

`expires` is a Unix time at most one hour ahead. A wrong or expired signature is `401`; personalized answers are sent with `Cache-Control: private, no-store`. On the demo project (4,288 people with a history) a personalized request takes 1.2 ms at p50 and 1.6 ms at p95, measured from the host.

Measured on the 30M-event seed with a 2,000-item catalog (`load-test.ps1`):

| | Result |
|---|---|
| Recommender, 16 concurrent clients inside the compose network | **p99 3.6 ms**, p50 0.5 ms, 22K requests/s, 0 errors (target p99 < 15 ms) |
| Model calculation: co_viewed / bought_together / popular / trending | 2.8 s / 0.9 s / 0.5 s / 0.6 s |
| Hit-rate evaluation query | 2.0 s |
| Person x item aggregation from the `item_id` column vs. `properties.item_id` | 216 ms vs. 231 ms |

The column is only 7% faster than reading the JSON property, because StarRocks' flat JSON already stores frequent keys as subcolumns; it was kept for simpler SQL and zone maps.

### Saved insights and dashboards

Any trend or funnel can be saved by name from its tab (`/api/v1/insights`). A dashboard (`/api/v1/dashboards`) is an ordered list of saved insights rendered as tiles; the date range picker applies to every tile, and a tile's title opens the insight for editing. Insights store the editor state, not the date range, so the same insight works for "last 24 hours" and "last 30 days". Project members can create and edit them; read API keys can only list them.

### Authentication

- **API keys** (`Authorization: Bearer <key>`) are scoped to one project. A `read` key (`rk_...`) queries analytics and cannot create deletion requests; a `catalog_write` key (`ck_...`) only reaches the catalog endpoints; a `server` key (`sk_...`) works only with the ingestion `/batch` endpoint and the Recommender's flag definitions, and the Query API refuses it.
- **Dashboard sessions:** `POST /api/v1/auth/login` sets an HttpOnly, `SameSite=Strict` cookie valid for 14 days. Requests then name the project in the `X-Project-Id` header, and the API checks the user's organization membership. `GET /api/v1/auth/me` returns the user and the projects they can access; `POST /api/v1/auth/logout` revokes the session. Organization roles are `owner`, `admin`, `editor` and `viewer`; `member` is accepted as a deprecated input alias and stored as `editor`. Owners and admins always see every project; editors and viewers can be restricted to an explicit project list.
- **Single sign-on (OIDC and SAML):** an owner configures per-organization OpenID Connect in Settings (`GET /api/v1/sso`, `PUT`/`DELETE /api/v1/sso/oidc`, `PUT /api/v1/sso/domains`, `PUT /api/v1/sso/enforcement`): issuer, client ID and secret, a default role (`viewer` or `editor`), and the email domains that route to the organization. Domains are declared by the owner; no DNS proof is required, and a domain belongs to one organization. "Sign in with SSO" asks for the work email, finds the organization by domain, and sends the browser to the provider's authorization endpoint with the authorization-code flow, PKCE S256, `state` and `nonce`. The callback validates the ID token signature (RS256 or ES256 from the discovered JWKS), issuer, audience/`azp`, expiry, issued-at, nonce and `email_verified`, then links an existing identity, accepts a pending invitation, or creates an SSO-only user for an email with no account; an existing account without a pending invitation in that organization must be added by an owner first. Removing a member also deletes their SSO identities for that organization, and SSO never re-adds an existing account after removal. An SSO session is scoped to the organization whose provider authenticated it: `/auth/me` and `X-Project-Id` only reach that organization's projects, and password change and account deletion answer `403 auth.sso_session_not_allowed`. SSO never grants owner or admin. The client secret is encrypted at rest with `SSO_ENCRYPTION_KEY` and never returned. Owners can enforce SSO: every non-owner password session is revoked and password sign-in, reset and change answer `403 auth.sso_required`; owners keep password sign-in as a break-glass. An organization enables either OIDC or SAML: `PUT /api/v1/sso/saml` stores the IdP entity ID, HTTP-Redirect SSO URL, signing certificate (PEM or base64 DER) and default role, and answer `409 sso.other_protocol_enabled` while the other protocol is enabled. The SP entity ID/metadata URL (`{PublicUrl}/api/v1/auth/sso/saml/metadata`) and ACS (`{PublicUrl}/api/v1/auth/sso/saml/acs`) derive from `Auth:PublicUrl`; `GET /api/v1/sso` returns them with the certificate subject and expiry. Start posts a deflated AuthnRequest with a random RelayState and the Lax `rd_sso` cookie; the ACS consumes the Redis transaction, verifies the signed assertion with the configured IdP certificate (exclusive C14N, enveloped signature, RSA-SHA256, SHA-256, Conditions, audience, bearer subject confirmation, Destination/InResponseTo/Recipient, NameID and email domain), records the assertion ID for replay protection, provisions exactly like OIDC and redirects to a one-time completion ticket. The top-level completion GET checks the Lax binding cookie, creates the organization-scoped `saml` session and returns to the dashboard, so the cross-site ACS POST never needs cookies or creates a session. Encrypted assertions, IdP-initiated SSO, single logout, signed AuthnRequests and metadata URL import are not supported.
- **SCIM provisioning:** owners create organization-scoped bearer tokens in Settings (`GET`/`POST`/`DELETE /api/v1/sso/scim-tokens`; the `scim_...` secret is returned once and only its SHA-256 hash is stored, with at most 5 active tokens). An identity provider calls `/scim/v2` through the dashboard origin with that token to manage organization membership: `GET`/`POST /Users`, `GET`/`PUT`/`PATCH`/`DELETE /Users/{id}`, plus `ServiceProviderConfig`, `ResourceTypes` and `Schemas`. `userName` is the email, normalized to lower case; when the organization declares SSO domains the email must use one. An unknown email becomes an `sso_only` user, an existing user without a membership is added, and both get the OIDC default role (`viewer` when no OIDC row exists) with all projects. `PUT`/`PATCH` support `active` in the standard and Entra forms (`"Replace"`, `"False"`), `displayName`, `name.givenName`/`name.familyName`, `externalId` and an unchanged `userName`; `userName` changes answer `400 mutability`. `active` is exactly "is a member of this organization"; the SCIM link only stores `externalId`, the role and the project access to restore. Deactivating copies the member's role, all-projects flag and project ids into the link, then removes the membership (and the SSO identities); reactivation re-adds the membership with that stored access (projects still in the organization). Removing a member in the dashboard deletes the SCIM link in the same transaction, and re-adding a SCIM-deactivated user through `/members` makes SCIM show them active again. Deleting removes the membership and the link, and an `sso_only` user without a password and no memberships left is deleted. Owners and admins are visible but answer `403` to changes. Filters are limited to `userName eq` and `externalId eq`; lists paginate with `startIndex`/`count` (max 200). Responses are `application/scim+json`, request bodies are capped at 64 KB and each valid token gets 1,200 requests per minute (`Scim:RequestsPerMinute`), while unauthenticated callers are limited per client IP (`Scim:UnauthenticatedRequestsPerMinute`, 60). Token authentication is cached for `Scim:TokenCacheSeconds` (30 s); revoking a token evicts it immediately on that instance. Groups are out of scope. Okta never deletes users on deactivation; Entra may send `DELETE`.
- Passwords are hashed with PBKDF2-SHA256 (600K iterations), and sign-in is rate limited to 10 attempts per minute per client IP.
- On first start, the Query API creates the `ADMIN_EMAIL` user as owner of every organization when the `users` table is empty.
- **Settings** (dashboard tab and `/api/v1/members`, `/api/v1/api-keys`, `/api/v1/auth/password`): owners and admins add members, either with a temporary password or by an invitation email whose single-use link (7 days) lets the new member set their own password, resend pending invitations, change roles and remove members; without e-mail, the Link button gives the manager a single-use link to pass on themselves (an invitation link, valid 7 days, for a pending member; a one-hour password reset link for an active one; `POST /api/v1/members/{id}/link`), and a member added without a password and without SMTP comes back with its invitation link; "Forgot your password?" on the sign-in screen emails a one-hour reset link (`POST /api/v1/auth/password/forgot`, always `202`, so it does not reveal which emails have accounts); anyone can change their own password, which signs out their other sessions. Members are `owner`, `admin`, `editor` or `viewer`; editors and viewers can be limited to selected projects (`PATCH /api/v1/members/{id}` with `all_projects` and `project_ids`). Admins cannot create or change owners, and the last owner cannot be demoted or leave. API keys are shown once at creation and stored only as a SHA-256 hash; revoking one takes effect immediately.
- **Account deletion:** `POST /api/v1/auth/account/delete` with the current password and typed email deletes the dashboard user immediately (no grace period), after the login rate limiter. It returns `200 {"api_keys_created": N}`; API keys the user created stay valid and must be revoked separately. A last owner with other members gets `409 account.last_owner`; a sole member gets `409 account.sole_member_organizations` unless the request sets `delete_organizations: true`, which deletes those organizations through the normal project-deletion path (PostgreSQL metadata immediately, StarRocks/replay cleanup by the worker after the usual delay). Contents created by the user stay with a null creator, the email is removed from alert/digest recipients (an email alert whose only recipient was the deleted user is removed), `platform_audit.actor_email` becomes `deleted-user`, sessions are revoked, and the cookie is cleared. Removing a pending invite also removes its `users` row when it has no other memberships. MFA, email change, an organization-deletion endpoint, membership-change audit and undo are out of scope.
- **Projects** (`/api/v1/project`, `/api/v1/projects`): the settings tab shows the current project's public key for the JS SDK and the ingestion API, its ingestion limit, whether visitor IP addresses are anonymized (`PATCH /api/v1/project` with `{"anonymize_ip": false}`) and whether autocapture is enabled (`GET`/`PUT /api/v1/project/autocapture`, managers), all with owner/admin permissions. Owners can create more projects in their organization; ingestion and the recommender pick up a new key or setting within 30 seconds. The same project card manages the base currency and exchange rates (`GET`/`PUT /api/v1/project/currency`, owners and admins): one current rate per currency, at most 50 currencies, with no external rate service. Owners can also delete a project (`DELETE /api/v1/project` with `{"confirm": "<project name>"}`, or the Settings tab): its PostgreSQL data (keys, insights, flags, cohorts, catalog, persons) goes at once, ingestion refuses its key within 30 seconds, and the person worker deletes its events, persons and cohort memberships from StarRocks after a delay that lets in-flight events land first (5 minutes by default, `ProjectDeletion__DelaySeconds`). The last project of an organization cannot be deleted, and raw events stay in Kafka for its 7-day retention. The same card sets the project's data retention (`PUT /api/v1/project/retention` with `retention_days`, owners): `30`, `90`, `180` or `365` days, `365` by default. Shortening it requires the project name in `confirm` and permanently deletes events and cohort-history rows older than `(UTC today) - retention_days`; the person worker runs the deletes daily, and ingestion rejects events older than the project's period. Each project also has a data region (`data_region`, `eu` or `us`) chosen at creation and fixed afterwards; this deployment runs one cell (`Region:Current`, `eu` locally). Analytics, ingestion and recommender requests that resolve a project from another region are refused with `421 Misdirected Request` and the correct regional host (`dashboard_url`, `ingest_url` or `recommender_url`), never proxied; control-plane calls (`GET /project`, `DELETE /project`, `POST /projects`, `GET /members`) work from any region.

### Session replay

Session replay is a separate SDK entry point (`@reapdeep/js/replay`) so the main SDK stays small. It records DOM snapshots and interactions with `@rrweb/record`, masks all input values, hides `.rd-mask` text and `.rd-no-capture` elements, and never captures canvas, cross-origin iframes, network or console activity. Sampling is deterministic per session id; changing the project sample rate mid-session can keep the chunks recorded before the change and drop later ones. A page flush is gzip-compressed NDJSON, sent in at most 1.5 MB decoded chunks to `POST /replay`; the server stores the bytes without decompressing them.

The project switch and sample rate are in Settings. Recordings are stored under `replay/{project_id}/{session_id}/{window_id}/{seq}` in any S3-compatible store (the local compose uses SeaweedFS; AWS S3 and R2 work through the same `ObjectStore` settings). Chunks are retained for `Replay:RetentionDays` and are removed when their person or project is deleted. The Recordings tab lists sessions and embeds the isolated `replay.html` player; the person page links to that person's recordings. The player's relaxed CSP allows inline styles and external images/fonts for replay fidelity, so a replayed page can request images or fonts from its original origins; it sends `Referrer-Policy: no-referrer` and keeps the main dashboard CSP strict.

### Add the SDK to a page

```html
<script src="reapdeep.min.js"></script>
<script>
  const rd = reapdeep.init('pk_dev_local', { apiHost: 'http://localhost:8000' })
  rd.capture('signed_up', { plan: 'pro' })
  rd.identify('user_123', { email: 'a@example.com' })
</script>
```

Page views (including SPA navigation), sessions, UTM parameters, batching, retries and `sendBeacon` on page unload are handled automatically. See [`sdk/js/README.md`](sdk/js/README.md).

### Send events from a server

Orders confirmed by a payment provider, back-office changes and history from another system belong on the server. A `server` key (Settings → API keys, `sk_...`) opens `POST /batch` on the Ingestion API:

```bash
curl -X POST http://localhost:8000/batch -H "Authorization: Bearer sk_..." -H "Content-Type: application/json" \
  -d '{"batch":[{"event":"order_completed","distinct_id":"customer-42","event_id":"order-1001","timestamp":"2026-09-20T10:15:00Z","properties":{"amount":49.9,"$ip":"203.0.113.7"}}]}'
```

Unlike the browser endpoint, a batch holds up to 5,000 events (10 MB), timestamps are stored as sent (anything older than 364 days or more than an hour ahead is rejected rather than moved), and no IP address or user agent is taken from the request: an optional `$ip` property supplies the visitor's address, anonymized like browser traffic. Event ids deduplicate retries for 10 minutes (`Ingestion__DedupSeconds`), so re-running a finished import later stores the events again; the per-project ingestion limit applies, answering `429` with `Retry-After`. Ingestion and the Recommender load server keys every 30 seconds, so a revoked key stops working within that time. A request with a server key that carries an `Origin` header (that is, one sent by a browser) is refused with `403`, so a key pasted into front-end code fails at once instead of working quietly.

Re-running an import is safe when each batch carries an `Idempotency-Key` header (1-200 visible ASCII characters): the first request with a key is written and its answer is kept for 400 days (`Ingestion__IdempotencyDays`); the same key again returns that answer with `Idempotent-Replay: true` and writes nothing, and while the first request is still running a second one gets `409` (`ingestion.request_in_progress`) and should retry. The key is per project and wins over the body, so a client must change it when the batch changes. Without a key, retries are still dropped for 10 minutes by `event_id`.

The .NET client in [`sdk/dotnet`](sdk/dotnet/README.md) wraps this: a background queue with retries for live events, `ImportAsync` for history, and feature flags evaluated in process from definitions it refreshes every 30 seconds (`GET /flags/definitions` on the Recommender, server key only), with the same hashing as the browser so the two agree for the same identity.

The Python client in [`sdk/python`](sdk/python/README.md) has the same surface: `capture`, `identify`, `set_person_properties`, `group_identify`, `import_events`, `flush`, `close`, and local flag evaluation. Install it from source with `pip install ./sdk/python`; it needs Python 3.10 or later and has no runtime dependencies. `ImportResult.accepted` includes duplicates; read `duplicates` for the already-sent count. Cohort conditions are treated as outside the cohort, and recommendations are not part of this SDK.

The Node client in [`sdk/node`](sdk/node/README.md) mirrors the same surface for ESM on Node.js 20 or later: `capture`, `identify`, `setPersonProperties`, `groupIdentify`, `importEvents`, `flush`, `shutdown`, and local flag evaluation. Install it from source with `cd sdk/node && npm install && npm run build`, then install the folder from the consuming project. It has no runtime dependencies. The same limitations apply: cohort conditions are outside the cohort, there are no recommendations, and `accepted` includes duplicates. Both server SDKs refuse to run in a browser by design; `/batch` rejects a server key sent with an `Origin` header.


### Mobile clients

The iOS and Android SDKs are client SDKs, so they use the public project key (`pk_...`) with `POST /capture`; they never embed a server key and never call `/batch`. They share the browser SDK contract: `$lib` is `reapdeep-ios` or `reapdeep-android`, the first anonymous id is a persisted UUIDv7, sessions are 30 minutes of inactivity and at most 24 hours, and `identify()` sends `$anon_distinct_id` only on the anonymous-to-identified transition. Events carry `$os`, `$os_version`, `$device_type` (`Mobile`/`Tablet`), `$screen_width`/`$screen_height`, `$app_version`, `$app_build`, `$device_model` and `$locale`. No advertising or vendor device ids are read. A reinstall creates a new anonymous person.

Both SDKs support `capture`, `identify(distinctId, setProperties?, setOnceProperties?)`, `setPersonProperties`, `register`/`unregister`, `reset`, `group`/`resetGroups`, `screen` (a custom `$screen` with `$screen_name`), `flush`, `optOut`/`optIn`/`isOptedOut`, feature flags and recommendations. There is no autocapture, session replay or `alias`. `screen()` is a custom event and is not part of web analytics, which is built from `$pageview` only.

#### iOS

The Swift package is in [`sdk/ios`](sdk/ios); it needs Swift 5.9 or later, supports iOS 15 and macOS 12, and has no dependencies. Add it as a local Swift package:

```swift
.package(path: "../ReapDeep/sdk/ios")
```

```swift
import ReapDeep

let client = ReapDeep(
    apiKey: "pk_...",
    host: "https://ingest.example.com",
    options: ReapDeepOptions(recommenderHost: "https://reco.example.com")
)
client.capture("checkout_started", properties: ["item_id": "linen-shirt", "price": 49])
client.identify("customer-42", setProperties: ["plan": "pro"])
let flags = try await client.loadFlags(properties: ["plan": "pro"])
if client.isEnabled("new-checkout") { ... }
await client.flush()
```

The UIKit lifecycle helper `ReapDeepLifecycle` flushes on `didEnterBackgroundNotification` inside a background task; `DeviceInfo.current` fills the device fields from `UIDevice`, `UIScreen` and `Bundle`. It is compiled only on Apple platforms and is **UNVERIFIED** here because this machine has no Xcode or iOS runtime. The Linux-testable core uses Foundation, `FoundationNetworking` for `URLSession`, and an injectable `HTTPTransport`; tests run with `swift test`.

`loadFlags` calls the public `GET /flags` and persists the returned values. `getFlag` returns a variant string, `true`, `false` or `nil` (disabled/unknown), and sends one `$feature_flag_called` exposure per key and response per process. `recommend` calls the public `GET /recommend`; `for_you` is available only when the app's backend supplies `distinctId`, `expires` and `signature`, exactly as for the browser SDK. `trackPurchase`, `trackRecommendationShown` and `trackRecommendationClicked` use the same event names and properties as `sdk/js`.

#### Android

The Gradle project is in [`sdk/android`](sdk/android). `reapdeep-core` is a Kotlin/JVM library (Java 8 target, Kotlin stdlib only, `org.json` supplied by Android), with Maven coordinates `com.reapdeep:reapdeep-core:0.1.0`. `reapdeep-android` is the Android adapter and `sample` is the e2e application. The adapter is opt-in: build it with `gradle -p sdk/android :reapdeep-android:build -Preapdeep.android=true` and an Android SDK installed; environment variables do not enable it. This environment has no Android SDK, so the adapter is **UNVERIFIED**. Add the modules to a consuming Gradle build with a composite `include`:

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
client.identify("customer-42", mapOf("plan" to "pro"))
val flags = client.loadFlags(mapOf("plan" to "pro"))
client.trackPurchase(listOf(mapOf("item_id" to "linen-shirt", "price" to 49)), "order-1001")
client.flush()
```

`ReapDeepAndroid` fills `DeviceInfo` from `Build`, resources and the package manager, and flushes with `flushAsync()` when the last started activity stops. It uses framework APIs only (no androidx); minSdk is 24. The JVM core is fully testable with `gradle test`; the adapter cannot be compiled here and is marked unverified. On a plain JVM, add `org.json:json` at runtime because the core declares it as `compileOnly`. `flush()`, `loadFlags()` and `recommend()` block and must not be called on the Android main thread; use `flushAsync()`, `loadFlagsAsync()` and `recommendAsync()` there.

#### Mobile limits

- The queue is persisted as JSON in the platform directory (`Application Support/ReapDeep/<api-key-hash>` on iOS, `filesDir/reapdeep/<api-key-hash>` on Android), flushes at 20 events or every 30 seconds, sends at most 100 events per request and keeps at most 1000; when full it drops the oldest event. Writes are atomic; corrupt state/queue files are ignored and replaced.
- Retries keep the same event ids on 408, 429, 5xx and network errors with exponential backoff from 1 s to 60 s, honoring `Retry-After`; other 4xx responses drop the batch and reach the optional `onError` callback. `401` reports `invalid project key`.
- The server deduplicates by `event_id` for 600 seconds. A request whose success response is lost and retried after that window can write the event twice.
- `optOut` clears the queue and stops queueing or sending; the choice is persisted. `reset` keeps the queue but creates a new anonymous id and session, and clears super properties, groups, remembered person properties and cached flags. The first anonymous id used for flag assignment is kept, matching `sdk/js`.
- Local HTTP needs an iOS ATS exception or an Android network-security cleartext exception; production should use HTTPS.
- No CocoaPods, Swift package registry, Maven Central, NuGet or npm publishing is configured. The package metadata exists only for local consumption.

## Example integration: an online store

An online store uses nothing but the public interfaces below, so everything here is something any customer can do.
[ReapSeek](https://github.com/guvenimat/ReapSeek), a separate multi-seller marketplace project, is used as a sample store
while developing and testing ReapDeep; ReapDeep does not depend on it.

```mermaid
sequenceDiagram
  participant B as Shopper's browser
  participant S as Store backend
  participant I as Ingestion API
  participant R as Recommender
  participant Q as Query API
  S->>Q: PUT /api/v1/items (catalog key, on every product change)
  B->>I: $pageview, product_viewed, add_to_cart (JS SDK)
  S->>R: similar, bought together, popular, for_you (signed)
  R-->>S: item ids, stock-aware
  S->>I: purchase / refund per order line (server side)
  S->>Q: cohorts and RFM segments (read key)
  Note over S: issues targeted coupons
  Q-->>S: alert webhook, HMAC signed
```

| Store feature | ReapDeep feature it uses |
|---|---|
| Product, cart and search tracking | JS SDK, identity merge on sign-in |
| "Customers also viewed", "Frequently bought together", "Popular", "Trending" | Recommender lists |
| "Recommended for you" on the home page | `for_you` with an HMAC-signed request |
| Revenue and refund reports | server-side `purchase` and `refund` events with stable ids |
| Coupon campaigns for "Customers at risk" or "Champions" | cohorts and RFM segments, person cohort lookup |
| Back office alerts when purchases drop or refunds spike | trend alerts with signed webhooks |
| Customer page with segment and recent activity | person RFM and event APIs |

## Performance

Measured with `deploy/local/load-test.ps1` on **a single machine** (16 CPU, 15 GB shared by Docker): the load generator, ingestion, Kafka, a single-node StarRocks and PostgreSQL all run on the same host. The numbers show where the bottlenecks are, not production capacity.

### Ingestion

| Scenario | Achieved | p50 | p95 | p99 | Lost events | Freshness | Ingestion API |
|---|---|---|---|---|---|---|---|
| 10K/s, batch 10, 30 s | 9,999/s | 4.0 ms | 6.5 ms | **7.0 ms** | 0 / 300K | - | 51% CPU, 30 MB |
| 10K/s sustained, batch 50, 60 s | 10,000/s | 6.1 ms | 7.2 ms | **7.4 ms** | 0 / 600K | **3.9 s** | 28% CPU, 31 MB |
| 50K/s peak, batch 100, 20 s | 49,975/s | 5.6 ms | 7.8 ms | **9.2 ms** | 0 / 1M | **10.6 s** | 113% CPU, 49 MB |

Targets: p99 < 50 ms, freshness < 30 s, no loss after `202`. All met with zero Routine Load error rows.

### Queries over 100M events

The seed is 100M events over 30 days, 150K identified persons and 300K distinct IDs. It takes 2.59 GB on disk (ZSTD, 27.3 bytes per event). Each query ran once cold and then 20 times warm.

| Query | p95 | Target |
|---|---|---|
| Trend, total count, daily | **110 ms** | < 1 s, met |
| Trend, unique users (person join) | **1,135 ms** | < 1 s, borderline |
| Trend, unique users + breakdown + filter | **1,115 ms** | < 1 s, borderline |
| Trend with person property filter | **779 ms** | < 1 s, met |
| Trend with exact deduplication | 1,404 ms | optional |
| Funnel, 3 steps, exact | 4,128 ms | < 3 s, **not met** on one node |
| Funnel, 3 steps, 10% sampling | **790 ms** | met (error ~0.3%) |
| Funnel + breakdown, 25% sampling | **1,243 ms** | met (error ~0.5%) |
| Events of one person (bucket pruning) | **28 ms** | - |

The optimizations that got us here: a fixed-offset time bucketing path when the range has no DST change, separate parallel queries instead of `GROUPING SETS`, aggregating to `(distinct_id, bucket)` before the person join, 64-bit hashes for deduplication and funnel keys, and optional deterministic person sampling for funnels. Exact results stay the default. The unique-user and exact-funnel numbers still need to be measured on a multi-node StarRocks cluster.

### Cohorts over 30M events

Measured on a 30M-event seed (the 100M run was stopped by host memory pressure on this machine), so compare each row with its own baseline, not with the 100M table above. The large cohort has 434K persons (about 580K distinct IDs).

| Query | Without cohort | With cohort | Target |
|---|---|---|---|
| First calculation of a cohort ("20+ pageviews in 30 days", 434K persons) | - | **434 ms** | - |
| Trend, total count | 60 ms | **215 ms** | < 1 s, met |
| Trend, unique users | 563 ms | **775 ms** (+38%) | < 1 s, met |
| Trend, unique users, breakdown by 2 cohorts | - | 1,086 ms | < 1 s, borderline |
| Funnel, 3 steps, exact (small cohort narrows the input) | 1,314 ms | **233 ms** | < 3 s, met |
| Funnel, breakdown by 2 cohorts | 1,371 ms | **1,072 ms** | < 3 s, met |
| Funnel, 10% sampling | 237 ms | **522 ms** | < 3 s, met |

The cohort filter is a colocated semi join. For unique users it is applied after the `(distinct_id, bucket)` pre-aggregation, which halved its cost (1,200 ms before). On raw-event queries (totals, funnels) a large cohort still costs a hash probe per event: well inside the targets, but more than the 20% overhead we aimed for.

### RFM and lifecycle over 30M events

Same 30M-event seed (1.5M purchase events, 525K customers in the 365-day window). The full benchmark run was stopped by host memory pressure before these scenarios, so they were measured afterwards one by one on the same data: 1 cold and 5 warm runs, highest warm time shown.

| Query | Slowest warm run | Target |
|---|---|---|
| RFM, 365-day window, all 525K customers | **609 ms** | < 1.5 s, met |
| RFM with a person property filter | 1,107 ms (others ~600 ms) | < 1.5 s, met |
| Lifecycle, weekly, any event, 90-day look-back | **800 ms** | < 2 s, met |
| Lifecycle, daily, `purchase`, 365-day look-back | **461 ms** | < 2 s, met |
| Lifecycle, weekly, any event, with a cohort filter | **673 ms** | < 2 s, met |
| First calculation of an `rfm_segment` cohort (Champions + Loyal, 103K persons) | **697 ms** | < 2 s, met |

The 1.1 s runs of the filtered RFM query overlapped with the person worker's 30 s local cohort refresh, which the benchmark normally pauses.

## Tests

```powershell
dotnet test tests/ReapDeep.UnitTests   # SQL builder tenancy and parameters, experiment statistics against scipy values, cohort, RFM, lifecycle and recommendation SQL, recommender selection, time ranges, passwords, user agents, migrations, and contract tests (below)

cd deploy/local
.\identity-test.ps1     # identity resolution, 13 end-to-end scenarios including property order after a worker backlog
.\auth-test.ps1         # sign-in, sessions, project access, CORS, X-Forwarded-For, StarRocks grants
.\deletion-test.ps1     # deletion requests and the batch job, end to end
.\settings-test.ps1     # members, roles, project access, password change, API keys, projects, IP anonymization, project deletion
.\sso-test.ps1          # OIDC SSO through the local Dex profile: discovery, authorization code + PKCE, session scoping, JIT provisioning, an existing user after removal, callback replay, binding-cookie mismatch, email-domain rejection, enforcement, cleanup; the three local Dex users use the fixed test passwords sso-alice-test, sso-bob-test and sso-carol-test
.\saml-test.ps1         # SAML SSO through the local SimpleSAMLphp profile (docker compose --profile sso up -d saml-idp): metadata, owner setup, full browser login, replay, binding-cookie mismatch, tampered response, email-domain rejection, cleanup; test users saml.dave@saml.example.com / saml-dave-test and saml.erin@other.example.org / saml-erin-test
.\scim-test.ps1         # SCIM 2.0 through nginx: discovery, token auth, create/filter/paginate, duplicate and domain rules, Entra and standard PATCH deactivation/reactivation, PUT mutability, protected owner, delete, token revoke, domain cleanup
.\data-retention-test.ps1  # per-project data retention: retention_days, confirmation, StarRocks delete floor, runs row, ingestion age limit, cleanup
.\data-region-test.ps1     # data regions: creation and validation, 421 from analytics/ingestion/recommender with regional hosts, immutability, cleanup
.\user-deletion-test.ps1 # account deletion, last owner, sole-member organization deletion, pending invite cleanup
.\ai-test.ps1           # platform and customer AI switches and features, platform admin access, explanations, the rule-based experiment decision, questions to trends and funnels, cohort and experiment design, the weekly note, caching (fake model only)
.\server-test.ps1       # server keys, /batch with historical timestamps and duplicates, flag definitions, the .NET SDK sample run inside the compose network, revocation
.\mobile-test.ps1       # fresh project, Swift and Kotlin samples in containers, events/flags/lib/os/device checks, project deletion
.\account-test.ps1      # invitation and password reset emails through Mailpit: single use, expiry, no account enumeration, rate limits
.\insights-test.ps1     # saved insights and dashboards, chart notes, actions, funnel and property correlation with sampling, API and browser
.\cohort-test.ps1       # cohorts: rules, reference checks, actions, identity merge, static lists, history snapshots and as-of filters, flag-use deletion guard, funnel step filters and breakdowns, recalculation, deletion
.\rfm-lifecycle-test.ps1  # RFM scores and segments with known answers, rfm_segment cohorts, lifecycle states and look-back, stickiness, saved insights
.\alerts-test.ps1       # alerts: validation, firing and resolving, signed webhooks to a local receiver, notification preferences, manual retry, test notifications, change and formula conditions, web analytics metrics, errors
.\destinations-test.ps1 # destinations: webhook batches and signatures, event filters, pause/resume, failing receivers, customer Kafka, S3 export and secrets, member access
.\warehouse-test.ps1 # ClickHouse and BigQuery: containers, schema, day export, persons snapshot, idempotent rerun, deletion, secrets
.\recommender-test.ps1  # catalog, key scopes, models from real events, the public Recommender, reasons, stock changes, signed for_you requests
.\flags-test.ps1       # feature flags: validation, access, variant and rollout shares over 6,000 identities, stable assignment, disabled flags, targeting, cohort-targeting deletion guard, project isolation, exposure events
.\experiments-test.ps1  # experiments: known-answer conversion, funnel, window and revenue results (z, t, p, CI), cumulative series, secondary metrics, sample size, analysis settings, Bayesian probabilities, sequential p-values, Holm correction, result notifications, excluded persons, conversions before exposure, SRM warning, variant lock, access, project isolation
.\web-test.ps1          # web analytics: known-answer sessions, bounces, durations, entry pages, referrers, UTM values and devices, time zone buckets, previous period, filters, cache, access, project isolation
.\heatmap-test.ps1      # heatmaps: disabled/enabled ingestion switch, known-answer bins and elements, viewport filters, rage clicks, validation, access, project isolation
.\geoip-test.ps1        # GeoIP country: /batch $ip lookup, client precedence, private IP, trends and web breakdown, metadata
.\groups-test.ps1       # group analytics: $groups, $groupidentify, unique groups, group funnels, filters/breakdowns, Groups API, type limit, deletion
.\query-test.ps1        # Query API: trends, funnels, retention, paths, events, persons, EXPLAIN, latency
.\data-quality-test.ps1 # schema report, type conflicts, descriptions, sensitive findings and the Settings switch
.\durability-test.ps1   # duplicate retries, Redis and Kafka outages without loss, dead letters, de-duplicated event list, ingestion quota, health check
.\kafka-auth-test.ps1   # a SASL-only broker: kafka-check, topic prefix, wrong credentials, ingestion over SASL, routine loads left alone
.\datastore-tls-test.ps1  # PostgreSQL and Redis over TLS with a private CA, migrations over TLS, plaintext refused, ingestion dedup through TLS Redis
.\observability-test.ps1  # health checks, metrics, traces and logs in Grafana, the routine load watchdog, rows StarRocks filters out, person worker backlog
.\scale-test.ps1        # two Query API instances: shared sessions, revocations seen at once, a shared request quota, Redis outage (needs --profile scale)
.\dashboard-test.ps1    # headless Chrome against the dashboard (Chrome DevTools Protocol)
.\load-test.ps1         # ingestion load, 100M seed, cohort calculation, query benchmark (incl. RFM and lifecycle), cleanup
```

`user-deletion-test.ps1` inserts one disposable organization, project and owner membership with psql because there is no organization-creation API; the deletion itself always goes through the API. `sso-test.ps1` inserts one disposable organization, project, a viewer membership for the SSO user and an owner membership for the admin to prove session scoping; the admin removes the SSO user through the API, so the SSO-only user row disappears. The uniquely named fixture organization stays behind, owned by the admin; the next run removes any leftover members from earlier fixture organizations before it starts. `saml-test.ps1` starts the pinned `kenchan0130/simplesamlphp` service in the `sso` profile, generates a ten-year local IdP signing key in a named volume, reads the entity ID, HTTP-Redirect SSO URL and certificate from its metadata, and configures the organization through the owner API. The local IdP users are `saml.dave@saml.example.com` / `saml-dave-test` (allowed domain) and `saml.erin@other.example.org` / `saml-erin-test` (rejected domain); the test restores the previous OIDC/domain state and removes the JIT user through the API.

```powershell
cd ../../dashboard
npm run lint            # oxlint: correctness, React hooks, accessibility
npm test                # component and formatting tests (vitest + Testing Library)

cd ../sdk/js
npm test                # SDK unit tests (vitest + jsdom)
.\demo\e2e.ps1          # real browser -> ingestion -> Kafka -> StarRocks

docker run --rm --memory 2g -v "${PWD}/../../sdk:/sdk" -w /sdk/ios swift:6.0-noble swift test
docker run --rm --memory 1536m -e GRADLE_OPTS=-Xmx768m -v "${PWD}/../../sdk:/sdk" -w /sdk/android gradle:8.10.2-jdk17 gradle test --no-daemon
```

Two helper scripts run the non-end-to-end checks with one command each: `deploy/local/unit-test.ps1` runs the .NET unit tests in the `mcr.microsoft.com/dotnet/sdk:10.0-noble-aot` container, so no local SDK is needed (pass `-Filter <name>` to select tests), and `deploy/local/dashboard-check.ps1` runs `npm ci` when `node_modules` is missing, then lint, tests and the production build in `dashboard/`.

The contract tests keep the hand-synchronized formats honest without running the stack: the event JSON written by ingestion must have exactly the fields the `events_from_kafka` routine load reads and the `events` table has; the person and distinct id payloads that the person worker and the deletion job write to the outbox must match their routine loads; no text ingestion writes may be longer, in UTF-8 bytes, than its StarRocks column; the SDK may only send fields the ingestion contract reads; and every field the dashboard's TypeScript types use must exist on the Query API contract of the same name.

The end-to-end suite also runs in GitHub Actions (`.github/workflows/e2e.yml`): on demand, it builds the local stack, runs the Query API, web analytics, heatmaps, cohort, RFM/lifecycle, insights and dashboard tests, and uploads the container logs when a step fails.

Useful commands:

```bash
docker compose exec starrocks mysql -h127.0.0.1 -P9030 -uroot
docker compose exec starrocks mysql -h127.0.0.1 -P9030 -uroot -e "SHOW ROUTINE LOAD FROM analytics\G"
docker compose --profile app down -v    # reset everything, including data
```

If StarRocks stops loading events, check `SHOW ROUTINE LOAD` first. A job that reports `PAUSED` after a backend outage is resumed with `RESUME ROUTINE LOAD FOR analytics.events_from_kafka`. A message that is not valid JSON (for example one written by hand with a byte order mark) stops the job at that offset; after checking it with `kafka-console-consumer.sh --partition P --offset O --max-messages 1`, skip exactly that message with `PAUSE ROUTINE LOAD`, `ALTER ROUTINE LOAD FOR analytics.events_from_kafka FROM KAFKA ("kafka_partitions" = "P", "kafka_offsets" = "O+1")` and `RESUME`. Never move an offset backwards: the rows in between would be loaded again.

Schema changes are migrations. `ReapDeep.Migrations` runs once before the services start (the `migrate` container): it applies the SQL files embedded from `src/ReapDeep.Migrations/Postgres` and `src/ReapDeep.Migrations/StarRocks` in version order, records each in the `schema_migrations` table under a PostgreSQL advisory lock, then creates or updates the StarRocks users, grants and resource groups from `.env` and sets the query queue variables. To change a schema, add the next numbered file (`0004_add_x.sql`) instead of editing an applied one; existing data is kept. StarRocks statements cannot run in a transaction, so a migration that stopped halfway is simply run again: tables use `IF NOT EXISTS` and routine loads that already exist are skipped. A database created by the old init scripts is recognized and its baseline is marked as applied. To run a .NET service outside Docker, pass connection strings through the environment, for example `ConnectionStrings__Postgres="Host=localhost;Database=reapdeep;Username=reapdeep;Password=<from .env>"`.

## Repository layout

```
src/ReapDeep.Ingestion      Ingestion API
src/ReapDeep.PersonWorker   identity resolution, cohort and recommendation calculation, deletion jobs
src/ReapDeep.QueryApi       Query API: feature folders (Analytics, Catalog, Cohorts, Persons, Insights, Organization, ...)
src/ReapDeep.Recommender    public recommendation and feature flag endpoints, served from memory
src/ReapDeep.Analytics      shared library: every StarRocks analytics query is built here (SqlBuilder, CohortSql, RfmSql, LifecycleSql, WebSql, RecommendationSql)
src/ReapDeep.ServiceDefaults  telemetry and health helpers shared by the services
src/ReapDeep.Migrations     PostgreSQL and StarRocks migrations, StarRocks users and grants
sdk/js                      browser SDK
sdk/ios                     Swift client SDK and sample app
sdk/android                 Kotlin/Android client SDK and sample app
sdk/dotnet                  .NET server SDK (ReapDeep.Server) and a sample app
sdk/python                  Python server SDK and a sample app
sdk/node                    Node.js server SDK and a sample app
dashboard                   React dashboard, served by nginx
tests/ReapDeep.LoadTest     load generator, 100M seeder, demo data and query benchmark
tests/ReapDeep.UnitTests    unit tests for the pure logic
docs/architecture.md        design decisions, alternatives and measurements
deploy/local                Docker Compose stack, Grafana dashboard and test scripts
```

Shared build settings and every NuGet package version live in `src/Directory.Build.props` and `src/Directory.Packages.props` (central package management, imported by `tests/`), the SDK version is pinned in `global.json`, and `.editorconfig` sets the formatting and C# style conventions. The dashboard is linted with oxlint rather than ESLint because typescript-eslint does not support TypeScript 7 yet.

## Status and limitations

ReapDeep is an early v1. It runs end to end locally but has not been operated in production yet.

- An alert notifies a single channel. Slack is reached through an incoming webhook rather than a Slack app, and e-mail alerts can only be created when an SMTP server is configured (`Alerts__Smtp__Host`).
- Destinations stream only events created after the destination exists; batch exports can backfill at most 30 days. A failing destination stops until it is fixed and resumed, and person deletion is not propagated to an external destination. The Kafka `test` action runs in the person worker; the API queues it and the dashboard polls the result. ClickHouse and BigQuery sync events and persons only; groups and cohorts are not synced.
- Invitation and reset emails need SMTP (`Alerts__Smtp__*`); without it managers share invitation and reset links themselves, and "Forgot your password?" answers `503`. Users are never deleted, only their memberships.
- A person's `created_at` is the time of their first `$identify` or `$set` event; earlier anonymous events without person properties do not move it.
- Retention and paths read raw events and join persons on every query; they are fast on the demo and test data but were not part of the 100M-event benchmark.
- RFM scores are relative to the customers in the report: a filter re-ranks only the matching customers. Amounts are summed as-is unless the project sets a base currency; without one, the report warns when it sees several currencies. With a base currency, a purchase in a currency without a rate counts as 0 revenue and is listed in `unconverted_currencies`.
- Cohort membership is the current membership: a 90-day trend filtered by a cohort uses who is in the cohort now, not who was in it on each day. Behavioral windows are limited to 90 days.
- A session that started before the selected range is counted from its first event inside it in the tables, while the tiles count it in the period in which it started; sessions are split only by the SDK's session id, not by a change of source. Country data comes from the GeoIP file; without it the country views are empty.
- AI answers are only as good as the model and the numbers behind them; on the generated demo data they are illustrative. The AI question builder knows trends and funnels only; cohort and experiment design are separate endpoints.
- Not in v1: selector-based actions and session replay for mobile. Mobile client SDKs exist for iOS and Android; the UIKit lifecycle and Android adapter are unverified here, and mobile has no autocapture, replay or `alias`. Server SDKs exist for .NET, Python and Node; the Python and Node clients cover events and flags but not recommendations, and both treat cohort conditions as outside the cohort.
- Experiments default to fixed-horizon frequentist tests with no multiple-comparison correction: in that mode looking at the results repeatedly while an experiment runs still inflates false positives, and several variants are each compared with the control without correction. Sequential mode (mSPRT always-valid p-values and confidence sequences) and Holm or Benjamini-Hochberg correction are opt-in per experiment; Bayesian probabilities and credible intervals are shown alongside the frequentist result. Up to three secondary metrics, per-metric event property filters and a sample size calculator are available.
- Behind a load balancer, set `ForwardedHeaders__TrustedNetworks` (CIDR list) on the ingestion and Query APIs; `X-Forwarded-For` is ignored otherwise. The Query API sends no CORS headers unless `QueryApi__CorsOrigins` is set.
- The deletion job runs every 30 s in the local compose file so tests finish quickly; the default is once a day (`Deletion__IntervalSeconds`). Raw events also stay in Kafka for its 7-day retention.

## License

Licensed under the [Apache License, Version 2.0](LICENSE). See [NOTICE](NOTICE) for attribution. GeoIP data is provided by [DB-IP](https://db-ip.com) under the [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) license.
