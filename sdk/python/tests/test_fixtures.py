import json
import sys
import unittest
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from reapdeep import ServerEvent
from reapdeep.client import _batch_body
from reapdeep.flags import LocalFlag

TESTDATA = Path(__file__).resolve().parents[2] / "testdata"


class FixtureTests(unittest.TestCase):
    def test_shared_flag_vectors(self) -> None:
        document = json.loads((TESTDATA / "flag-vectors.json").read_text(encoding="utf-8"))
        flags = {flag.key: flag for flag in LocalFlag.parse_definitions({"flags": document["flags"]})}
        checked = 0
        for person in document["people"]:
            identity = person["identity"]
            properties = {name: str(value) for name, value in person["properties"].items()}
            for key, flag in flags.items():
                expected = document["expected"][key][identity]
                result = flag.evaluate(identity, properties)
                self.assertEqual(expected["enabled"], result.enabled, f"{key}/{identity}")
                self.assertEqual(expected["variant"], result.variant, f"{key}/{identity}")
                checked += 1
        self.assertEqual(18 * 8, checked)

    def test_ingestion_fields_match_the_shared_fixture(self) -> None:
        fixture = json.loads((TESTDATA / "ingestion-fields.json").read_text(encoding="utf-8"))
        body = json.loads(_batch_body([ServerEvent(
            "order_completed",
            "customer-42",
            {"amount": 49.9, "$ip": "203.0.113.7"},
            timestamp=datetime(2026, 10, 1, 12, 0, 0, tzinfo=timezone.utc),
            event_id="order-1",
            groups={"company": "acme"},
        )]).decode("utf-8"))
        event = body["batch"][0]
        self.assertLessEqual(set(body), set(fixture["batch_request"]))
        self.assertLessEqual(set(event), set(fixture["event"]))
        self.assertEqual({"event", "distinct_id", "event_id", "timestamp", "properties"}, set(event))


if __name__ == "__main__":
    unittest.main()
