import hashlib
import json
import math
from dataclasses import dataclass
from decimal import Decimal
from typing import Any, Mapping

BUCKETS = 10_000


@dataclass(frozen=True)
class FlagValue:
    enabled: bool
    variant: str | None = None

    @staticmethod
    def off() -> "FlagValue":
        return FlagValue(False, None)


def flag_text(value: Any) -> str:
    if isinstance(value, str):
        return value
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, Decimal):
        return format(value, "f")
    if isinstance(value, float):
        return repr(value) if math.isfinite(value) else ""
    if isinstance(value, int):
        return str(value)
    return str(value)


def _condition_text(value: Any) -> str:
    if isinstance(value, str):
        return value
    if value is True:
        return "true"
    if value is False:
        return "false"
    return json.dumps(value, separators=(",", ":"), ensure_ascii=False)


def _number(value: Any) -> float | None:
    if isinstance(value, bool):
        return None
    if isinstance(value, (int, float)):
        number = float(value)
    elif isinstance(value, str):
        try:
            number = float(value)
        except ValueError:
            return None
    else:
        return None
    return number if math.isfinite(number) else None


def _bucket(key: str, salt: str, purpose: str, identity: str) -> int:
    digest = hashlib.sha256(f"{key}.{salt}.{purpose}.{identity}".encode("utf-8")).digest()
    return int.from_bytes(digest[:8], "big") % BUCKETS


class LocalCondition:
    def __init__(self, property_name: str, op: str, value: Any = None) -> None:
        self.property = property_name
        self.op = op
        self.values = []
        self.number = None
        if value is not None:
            self.values = [_condition_text(item) for item in value] if isinstance(value, list) else [_condition_text(value)]
            if op in ("gt", "gte", "lt", "lte"):
                self.number = _number(value)

    def matches(self, properties: Mapping[str, str]) -> bool:
        if self.op == "in_cohort":
            return False
        if self.op == "not_in_cohort":
            return True
        found = self.property in properties
        actual = properties.get(self.property)
        if self.op == "is_set":
            return found
        if self.op == "is_not_set":
            return not found
        if self.op in ("eq", "in"):
            return found and any(self._equal(actual, expected) for expected in self.values)
        if self.op in ("neq", "not_in"):
            return not found or not any(self._equal(actual, expected) for expected in self.values)
        if self.op == "contains":
            return found and bool(self.values) and self.values[0].lower() in actual.lower()
        if self.op == "not_contains":
            return not found or not self.values or self.values[0].lower() not in actual.lower()
        return found and self._compare(actual)

    def _compare(self, actual: str | None) -> bool:
        left = _number(actual)
        if left is None or self.number is None:
            return False
        if self.op == "gt":
            return left > self.number
        if self.op == "gte":
            return left >= self.number
        if self.op == "lt":
            return left < self.number
        if self.op == "lte":
            return left <= self.number
        return False

    @staticmethod
    def _equal(actual: str | None, expected: str) -> bool:
        if actual is None:
            return False
        if actual.lower() == expected.lower():
            return True
        left = _number(actual)
        right = _number(expected)
        return left is not None and right is not None and left == right


class LocalFlag:
    def __init__(self, key: str, salt: str, rollout_percentage: int, variants: list[tuple[str, int]], conditions: list[LocalCondition]) -> None:
        self.key = key
        self.salt = salt
        self.rollout_buckets = rollout_percentage * (BUCKETS // 100)
        upper = 0
        self.variants = []
        for variant_key, percentage in variants:
            upper += percentage * (BUCKETS // 100)
            self.variants.append((variant_key, upper))
        self.conditions = conditions

    def evaluate(self, identity: str, properties: Mapping[str, str]) -> FlagValue:
        if any(not condition.matches(properties) for condition in self.conditions):
            return FlagValue.off()
        if _bucket(self.key, self.salt, "r", identity) >= self.rollout_buckets:
            return FlagValue.off()
        if not self.variants:
            return FlagValue(True, None)
        bucket = _bucket(self.key, self.salt, "v", identity)
        for variant_key, upper in self.variants:
            if bucket < upper:
                return FlagValue(True, variant_key)
        return FlagValue.off()

    @staticmethod
    def parse_definitions(document: Mapping[str, Any]) -> list["LocalFlag"]:
        flags = []
        for flag in document.get("flags", []):
            variants = [(variant["key"], int(variant["percentage"])) for variant in flag.get("variants", [])]
            conditions = [
                LocalCondition(condition["property"], condition["op"], condition.get("value"))
                for condition in flag.get("conditions", [])
            ]
            flags.append(LocalFlag(flag["key"], flag["salt"], int(flag["rollout_percentage"]), variants, conditions))
        return flags
