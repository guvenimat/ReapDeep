# reapdeep

Server-side Python client for ReapDeep: event import with a server key and local feature flag evaluation.

It needs a **server key** (`sk_...`). Keep it on the server: it can write events for any person in the project and read every flag's targeting rules. Never use this SDK in a browser; ingestion refuses a server key sent with an `Origin` header.

## Install from source

```bash
pip install ./sdk/python
```

## Set up

```python
from reapdeep import ReapDeep, ReapDeepOptions

client = ReapDeep(ReapDeepOptions(
    server_key="sk_...",
    ingestion_url="http://localhost:8000",
    recommender_url="http://localhost:8002",
))
```

Create one client for the application and close it on shutdown; `close()` sends what is still queued.

## Events

```python
client.capture("order_completed", "customer-42", {
    "order_id": "1001",
    "amount": 49.90,
    "$ip": "203.0.113.7",
})
client.identify("customer-42", anonymous_id="browser-id", set={"plan": "pro"})
client.set_person_properties("customer-42", set_once={"first_order": "1001"}, unset=["trial_ends"])
client.group_identify("customer-42", "company", "acme", {"plan": "pro"})
client.capture("order_completed", "customer-42", groups={"company": "acme"})
```

`capture` only queues. The queue is sent every `flush_interval` (5 s) or when `batch_size` (500) events are waiting, through `POST /batch`. Retries use the same body and idempotency key, honour `Retry-After`, back off exponentially, and stop after `max_attempts` (4). A rejected batch is not retried. When the queue is full, the newest event is dropped and counted in `dropped_events`.

The server takes no IP address or user agent from these requests. Pass `$ip` to attribute an event to a visitor's address.

## Importing history

```python
from reapdeep import ServerEvent

result = client.import_events(
    ServerEvent("order_completed", order.customer_id, {"order_id": order.id, "amount": order.total},
                timestamp=order.completed_at, event_id=f"order-{order.id}")
    for order in orders
)
print(result.accepted, result.rejected, result.duplicates)
```

`import_events` sends batches of 5,000. Each batch carries an `Idempotency-Key` made from its content, so running the same import again writes nothing twice; `replayed_batches` counts the responses that came from the server's record. `accepted` includes duplicates; read `duplicates` for the already-sent count.

## Feature flags

```python
client.load_flags()
if client.is_enabled("new-checkout", "customer-42", {"plan": "pro"}):
    show_new_checkout()
variant = client.get_flag("similar-model", "customer-42")
```

Definitions are downloaded from `GET /flags/definitions` with the server key and refreshed every 30 seconds. Evaluation happens in process with the same hashing and rules as the Recommender and the browser SDK. Cohort conditions cannot be evaluated locally: `in_cohort` is false and `not_in_cohort` is true. `get_flag` and `is_enabled` send one `$feature_flag_called` exposure per (flag, identity, response); `get_all_flags` never sends exposures.

## Limitations

- Cohort conditions are always treated as if the person is outside the cohort.
- Recommendations are not part of this SDK.
- `accepted` in `ImportResult` includes duplicates.
- Server keys must stay on the server; `/batch` rejects requests with an `Origin` header.
