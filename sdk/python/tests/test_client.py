import json
import math
import re
import sys
import unittest
from datetime import datetime, timedelta, timezone
from decimal import Decimal
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from fake_server import FakeServer
from reapdeep import ImportResult, ReapDeep, ReapDeepError, ReapDeepOptions, ServerEvent
from reapdeep.client import _retry_delay

DEFINITIONS = {
    "flags": [
        {"key": "new-checkout", "salt": "s1", "rollout_percentage": 40, "variants": [], "conditions": []},
        {"key": "similar-model", "salt": "s2", "rollout_percentage": 100,
         "variants": [{"key": "co_viewed", "percentage": 50}, {"key": "co_viewed_weighted", "percentage": 50}], "conditions": []},
        {"key": "vip", "salt": "s3", "rollout_percentage": 100, "variants": [], "conditions": [
            {"property": "plan", "op": "in", "value": ["pro", "Team"]},
            {"property": "orders", "op": "gte", "value": 3},
            {"property": "email", "op": "not_contains", "value": "@example.test"},
        ]},
        {"key": "not-beta", "salt": "s4", "rollout_percentage": 50, "variants": [], "conditions": [
            {"property": "$cohort", "op": "not_in_cohort", "value": 7},
        ]},
    ]
}


def accepted(count: int, replay: bool = False) -> tuple[int, dict[str, int], dict[str, str]]:
    headers = {"Idempotent-Replay": "true"} if replay else {}
    return 202, {"accepted": count, "rejected": 0, "duplicates": 0}, headers


class ClientTests(unittest.TestCase):
    def setUp(self) -> None:
        self.server = FakeServer().start()
        self.addCleanup(self.server.stop)

    def client(self, **overrides: object) -> ReapDeep:
        options = ReapDeepOptions(
            server_key="sk_test",
            ingestion_url=self.server.url,
            recommender_url=self.server.url,
            flush_interval=3600,
            **overrides,
        )
        client = ReapDeep(options, background=False)
        client._delay = lambda _: None
        self.addCleanup(client.close)
        return client

    def test_events_are_written_with_any_property_shape(self) -> None:
        client = self.client()
        at = datetime(2026, 3, 1, 12, 0, 0, tzinfo=timezone(timedelta(hours=3)))
        client.capture("purchase", "user-1", {
            "amount": Decimal("49.90"),
            "count": 2,
            "paid": True,
            "tags": ["a", "b"],
            "meta": {"k": "v"},
            "broken": math.nan,
            "$lib": "spoofed",
        }, timestamp=at, event_id="evt-1")
        client.flush()

        event = json.loads(self.server.batch_requests()[0]["body"])["batch"][0]
        properties = event["properties"]
        self.assertEqual("2026-03-01T09:00:00.0000000+00:00", event["timestamp"])
        self.assertEqual("evt-1", event["event_id"])
        self.assertEqual(49.9, properties["amount"])
        self.assertIs(True, properties["paid"])
        self.assertEqual("b", properties["tags"][1])
        self.assertEqual("v", properties["meta"]["k"])
        self.assertIsNone(properties["broken"])
        self.assertEqual("python", properties["$lib"])
        self.assertEqual("0.1.0", properties["$lib_version"])

    def test_groups_are_written_into_each_event(self) -> None:
        client = self.client()
        client.capture("page", "u-1", groups={"company": "acme"})
        client.flush()

        event = json.loads(self.server.batch_requests()[0]["body"])["batch"][0]
        self.assertEqual("acme", event["properties"]["$groups"]["company"])

    def test_group_identify_writes_type_key_and_set(self) -> None:
        client = self.client()
        client.group_identify("u-1", "company", "acme", {"plan": "pro"})
        client.flush()

        event = json.loads(self.server.batch_requests()[0]["body"])["batch"][0]
        properties = event["properties"]
        self.assertEqual("$groupidentify", event["event"])
        self.assertEqual("company", properties["$group_type"])
        self.assertEqual("acme", properties["$group_key"])
        self.assertEqual("pro", properties["$group_set"]["plan"])
        self.assertEqual("acme", properties["$groups"]["company"])

    def test_identify_merges_anonymous_id_only_when_different(self) -> None:
        client = self.client()
        client.identify("u-1", "anon-1", {"plan": "pro"})
        client.identify("u-1", "u-1")
        client.flush()

        events = json.loads(self.server.batch_requests()[0]["body"])["batch"]
        self.assertEqual("anon-1", events[0]["properties"]["$anon_distinct_id"])
        self.assertEqual("pro", events[0]["properties"]["$set"]["plan"])
        self.assertNotIn("$anon_distinct_id", events[1]["properties"])

    def test_set_person_properties_sends_set_once_and_unset(self) -> None:
        client = self.client()
        client.set_person_properties("u-1", set={"plan": "pro"}, set_once={"first": "1"}, unset=["trial"])
        client.flush()

        properties = json.loads(self.server.batch_requests()[0]["body"])["batch"][0]["properties"]
        self.assertEqual("$set", json.loads(self.server.batch_requests()[0]["body"])["batch"][0]["event"])
        self.assertEqual("pro", properties["$set"]["plan"])
        self.assertEqual("1", properties["$set_once"]["first"])
        self.assertEqual(["trial"], properties["$unset"])

    def test_transient_failures_are_retried_with_the_same_body_and_server_key(self) -> None:
        self.server.responses = [(503, "busy", {}), (503, "busy", {})]
        client = self.client()
        client.capture("signup", "user-1")
        client.flush()

        requests = self.server.batch_requests()
        self.assertEqual(3, len(requests))
        self.assertEqual(1, len({request["body"] for request in requests}))
        self.assertTrue(all(request["headers"]["Authorization"] == "Bearer sk_test" for request in requests))
        self.assertTrue(all(request["path"] == "/batch" for request in requests))
        self.assertEqual(0, client.queued_events)

    def test_a_rejected_batch_is_not_retried_and_counts_as_dropped(self) -> None:
        self.server.responses = [(401, {"error": "no", "code": "ingestion.server_key_required"}, {})]
        client = self.client()
        client.capture("signup", "user-1")
        with self.assertRaises(ReapDeepError) as caught:
            client.flush()
        self.assertEqual(401, caught.exception.status_code)
        self.assertEqual(1, len(self.server.batch_requests()))
        self.assertEqual(1, client.dropped_events)

    def test_retry_after_wins_over_backoff(self) -> None:
        self.assertEqual(1.0, _retry_delay("1", 3))
        self.assertEqual(2.0, _retry_delay(None, 3))
        self.assertEqual(30.0, _retry_delay(None, 12))

    def test_import_sends_chunks_of_5000_with_event_ids_and_sums_results(self) -> None:
        client = self.client()
        at = datetime(2026, 10, 1, 12, 0, 0, tzinfo=timezone.utc)
        result = client.import_events(ServerEvent("order", f"c{i}", timestamp=at) for i in range(12_001))

        self.assertEqual(ImportResult(12_001, 0, 0), result)
        self.assertEqual([5000, 5000, 2001], [len(json.loads(request["body"])["batch"]) for request in self.server.batch_requests()])
        for request in self.server.batch_requests():
            for event in json.loads(request["body"])["batch"]:
                self.assertTrue(event["event_id"])

    def test_rerunning_an_import_sends_the_same_keys_and_counts_replays(self) -> None:
        self.server.responses = [accepted(5000), accepted(2000), accepted(5000, True), accepted(2000, True)]
        client = self.client()
        at = datetime(2026, 10, 1, 12, 0, 0, tzinfo=timezone.utc)
        orders = [ServerEvent("order", f"c{i}", {"amount": i}, timestamp=at + timedelta(minutes=i)) for i in range(7000)]

        first = client.import_events(orders)
        second = client.import_events(orders)

        keys = [request["headers"]["Idempotency-Key"] for request in self.server.batch_requests()]
        self.assertEqual(keys[:2], keys[2:])
        self.assertNotEqual(keys[0], keys[1])
        self.assertTrue(all(re.fullmatch(r"import-[0-9a-f]{64}", key) for key in keys))
        self.assertNotEqual(
            json.loads(self.server.batch_requests()[0]["body"])["batch"][0]["event_id"],
            json.loads(self.server.batch_requests()[2]["body"])["batch"][0]["event_id"],
        )
        self.assertEqual((7000, 0), (first.accepted, first.replayed_batches))
        self.assertEqual((7000, 2), (second.accepted, second.replayed_batches))

    def test_import_keys_follow_content_and_the_given_event_ids(self) -> None:
        client = self.client()
        at = datetime(2026, 10, 1, 12, 0, 0, tzinfo=timezone.utc)

        def key(event_id: str, amount: int) -> str:
            client.import_events([ServerEvent("order", "c1", {"amount": amount}, timestamp=at, event_id=event_id)])
            return self.server.batch_requests()[-1]["headers"]["Idempotency-Key"]

        self.assertEqual(key("e1", 5), key("e1", 5))
        self.assertNotEqual(key("e1", 5), key("e1", 6))
        self.assertNotEqual(key("e1", 5), key("e2", 5))

    def test_background_batches_carry_a_key_and_an_in_progress_answer_is_retried(self) -> None:
        self.server.responses = [(409, {"error": "in progress", "code": "ingestion.request_in_progress"}, {"Retry-After": "0"})]
        client = self.client()
        client.capture("view", "u1")
        client.close()

        requests = self.server.batch_requests()
        self.assertEqual(2, len(requests))
        keys = [request["headers"]["Idempotency-Key"] for request in requests]
        self.assertEqual(keys[0], keys[1])
        self.assertTrue(re.fullmatch(r"batch-[0-9a-f]{64}", keys[0]))

    def test_a_full_queue_drops_new_events_and_close_flushes_the_rest(self) -> None:
        client = self.client(batch_size=2, max_queue_size=3)
        for index in range(5):
            client.capture("view", f"u{index}")
        self.assertEqual(2, client.dropped_events)
        client.close()

        total = sum(len(json.loads(request["body"])["batch"]) for request in self.server.batch_requests())
        self.assertEqual(3, total)

    def test_flags_are_evaluated_locally_and_each_exposure_is_sent_once(self) -> None:
        self.server.definitions = DEFINITIONS
        client = self.client()
        self.assertIsNone(client.get_flag("vip", "user-1"))
        client.load_flags()
        properties = {"plan": "Pro", "orders": 5, "email": "a@example.com", "tags": ["x"]}

        self.assertTrue(client.is_enabled("vip", "user-1", properties))
        self.assertTrue(client.is_enabled("vip", "user-1", properties))
        self.assertFalse(client.is_enabled("vip", "user-1", {"plan": "free"}))
        self.assertIsNone(client.get_flag("unknown", "user-1"))
        variant = client.get_flag("similar-model", "user-1")
        self.assertIn(variant.variant if variant is not None else None, ["co_viewed", "co_viewed_weighted"])
        before = client.queued_events
        self.assertEqual(4, len(client.get_all_flags("user-1")))
        self.assertEqual(before, client.queued_events)
        client.flush()

        exposures = [
            event["properties"]["$feature_flag_response"]
            for request in self.server.batch_requests()
            for event in json.loads(request["body"])["batch"]
            if event["event"] == "$feature_flag_called"
        ]
        self.assertEqual([True, False, variant.variant if variant is not None else None], exposures)
        self.assertEqual("Bearer sk_test", self.server.requests[0]["headers"]["Authorization"])
        self.assertEqual("/flags/definitions", self.server.requests[0]["path"])

    def test_server_timestamps_are_kept_as_sent(self) -> None:
        client = self.client()
        at = datetime(2026, 11, 18, 12, 0, 0, tzinfo=timezone.utc) - timedelta(days=300)
        client.capture("order", "u1", timestamp=at)
        client.flush()
        event = json.loads(self.server.batch_requests()[0]["body"])["batch"][0]
        self.assertEqual(at.strftime("%Y-%m-%dT%H:%M:%S.0000000+00:00"), event["timestamp"])

    def test_ip_property_is_kept_for_the_server(self) -> None:
        client = self.client()
        client.capture("order", "u1", {"$ip": "203.0.113.77", "plan": "pro"})
        client.flush()
        properties = json.loads(self.server.batch_requests()[0]["body"])["batch"][0]["properties"]
        self.assertEqual("203.0.113.77", properties["$ip"])
        self.assertEqual("pro", properties["plan"])


if __name__ == "__main__":
    unittest.main()
