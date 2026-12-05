import json
import os
import sys
from datetime import datetime, timedelta, timezone

from reapdeep import ReapDeep, ReapDeepOptions, ServerEvent


def main() -> None:
    tag = sys.argv[1] if len(sys.argv) > 1 else "sample"
    options = ReapDeepOptions(
        server_key=os.environ["ReapDeep__ServerKey"],
        ingestion_url=os.environ.get("ReapDeep__IngestionUrl", "http://localhost:8000"),
        recommender_url=os.environ.get("ReapDeep__RecommenderUrl", "http://localhost:8002"),
    )
    start = datetime.now(timezone.utc) - timedelta(days=60)
    orders = [
        ServerEvent(
            "order_completed",
            f"customer-{tag}-{index % 40}",
            {"tag": tag, "amount": 10 + index, "channel": "phone"},
            start + timedelta(minutes=index),
        )
        for index in range(120)
    ]
    with ReapDeep(options) as client:
        client.load_flags()
        imported = client.import_events(orders)
        customer = f"customer-{tag}-1"
        plan = {"plan": "pro"}
        client.identify(customer, f"anon-{tag}", plan)
        enabled = client.is_enabled(f"srv-{tag}", customer, plan)
        client.capture("checkout_started", customer, {"tag": tag, "new_checkout": enabled})
        client.flush()
        print(json.dumps({
            "imported": imported.accepted,
            "rejected": imported.rejected,
            "flags_loaded": client.flags_loaded,
            "flag_enabled": enabled,
        }, separators=(",", ":")))


if __name__ == "__main__":
    main()
