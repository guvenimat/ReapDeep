import atexit
import hashlib
import json
import math
import threading
import time
import uuid
from collections import deque
from dataclasses import dataclass, replace
from datetime import date, datetime, timezone
from decimal import Decimal
from email.utils import parsedate_to_datetime
from typing import Any, Callable, Iterable, Mapping
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

from ._version import __version__
from .flags import FlagValue, LocalFlag, flag_text

LIB = "python"
MAX_IMPORT_BATCH = 5000
MAX_RETRY_DELAY = 30.0
IDEMPOTENCY_HEADER = "Idempotency-Key"
REPLAY_HEADER = "Idempotent-Replay"
MAX_EXPOSURES = 50_000


class ReapDeepError(Exception):
    def __init__(self, message: str, status_code: int | None = None) -> None:
        super().__init__(message)
        self.status_code = status_code


@dataclass(frozen=True)
class ServerEvent:
    event: str
    distinct_id: str
    properties: Mapping[str, Any] | None = None
    timestamp: datetime | date | str | None = None
    event_id: str | None = None
    groups: Mapping[str, str] | None = None


@dataclass(frozen=True)
class ImportResult:
    accepted: int = 0
    rejected: int = 0
    duplicates: int = 0
    replayed_batches: int = 0

    def add(self, other: "ImportResult") -> "ImportResult":
        return ImportResult(
            self.accepted + other.accepted,
            self.rejected + other.rejected,
            self.duplicates + other.duplicates,
            self.replayed_batches + other.replayed_batches,
        )


@dataclass
class ReapDeepOptions:
    server_key: str
    ingestion_url: str = "http://localhost:8000"
    recommender_url: str = "http://localhost:8002"
    flush_interval: float = 5.0
    batch_size: int = 500
    max_queue_size: int = 10_000
    flag_refresh_interval: float = 30.0
    max_attempts: int = 4
    send_flag_exposures: bool = True
    on_error: Callable[[BaseException], None] | None = None


def _timestamp(value: datetime | date | str) -> str:
    if isinstance(value, str):
        return value
    if isinstance(value, datetime):
        if value.tzinfo is None:
            value = value.replace(tzinfo=timezone.utc)
        value = value.astimezone(timezone.utc)
        return value.strftime("%Y-%m-%dT%H:%M:%S.") + f"{value.microsecond:06d}0+00:00"
    if isinstance(value, date):
        return value.isoformat()
    raise TypeError("timestamp must be a datetime, date or string")


def _json_value(value: Any, depth: int = 0) -> Any:
    if depth > 16:
        return None
    if value is None or isinstance(value, str) or isinstance(value, bool) or isinstance(value, int):
        return value
    if isinstance(value, float):
        return value if math.isfinite(value) else None
    if isinstance(value, Decimal):
        return float(value) if value.is_finite() else None
    if isinstance(value, datetime):
        return _timestamp(value)
    if isinstance(value, date):
        return value.isoformat()
    if isinstance(value, uuid.UUID):
        return str(value)
    if isinstance(value, Mapping):
        return {str(name): _json_value(item, depth + 1) for name, item in value.items()}
    if isinstance(value, (list, tuple, set)):
        return [_json_value(item, depth + 1) for item in value]
    return str(value)


def _event_payload(event: ServerEvent) -> dict[str, Any]:
    properties: dict[str, Any] = {}
    if event.properties:
        for name, value in event.properties.items():
            if name in ("$lib", "$lib_version"):
                continue
            if name == "$groups" and event.groups:
                continue
            properties[str(name)] = _json_value(value)
    if event.groups:
        properties["$groups"] = {str(name): str(key) for name, key in event.groups.items()}
    properties["$lib"] = LIB
    properties["$lib_version"] = __version__
    payload: dict[str, Any] = {"event": event.event, "distinct_id": event.distinct_id}
    if event.event_id is not None:
        payload["event_id"] = event.event_id
    if event.timestamp is not None:
        payload["timestamp"] = _timestamp(event.timestamp)
    payload["properties"] = properties
    return payload


def _batch_payload(events: Iterable[ServerEvent]) -> dict[str, Any]:
    return {"batch": [_event_payload(event) for event in events]}


def _batch_body(events: Iterable[ServerEvent]) -> bytes:
    return json.dumps(_batch_payload(events), separators=(",", ":"), ensure_ascii=False, allow_nan=False).encode("utf-8")


def _new_event_id() -> str:
    return uuid.uuid4().hex


def _short(text: str) -> str:
    return text if len(text) <= 300 else text[:300]


def _transient(status: int) -> bool:
    return status in (408, 409, 429) or status >= 500


def _retry_delay(retry_after: str | None, attempt: int) -> float:
    wait: float | None = None
    if retry_after:
        try:
            wait = float(retry_after)
        except ValueError:
            try:
                when = parsedate_to_datetime(retry_after)
                if when.tzinfo is None:
                    when = when.replace(tzinfo=timezone.utc)
                wait = (when - datetime.now(timezone.utc)).total_seconds()
            except (TypeError, ValueError, OverflowError):
                wait = None
    if wait is None:
        wait = 0.5 * (2 ** (attempt - 1))
    return min(max(wait, 0.0), MAX_RETRY_DELAY)


def _flag_properties(properties: Mapping[str, Any] | None) -> dict[str, str]:
    result: dict[str, str] = {}
    if not properties:
        return result
    for name, value in properties.items():
        if value is None or isinstance(value, (list, tuple, dict, set)):
            continue
        result[str(name)] = flag_text(value)
    return result


class ReapDeep:
    def __init__(self, options: ReapDeepOptions, background: bool = True) -> None:
        if not options.server_key:
            raise ValueError("server_key is required")
        if options.batch_size < 1 or options.batch_size > MAX_IMPORT_BATCH:
            raise ValueError(f"batch_size must be between 1 and {MAX_IMPORT_BATCH}")
        if options.max_queue_size < options.batch_size:
            raise ValueError("max_queue_size must be at least batch_size")
        if options.max_attempts < 1:
            raise ValueError("max_attempts must be at least 1")
        self.options = options
        self._batch_url = options.ingestion_url.rstrip("/") + "/batch"
        self._flags_url = options.recommender_url.rstrip("/") + "/flags/definitions"
        self._background = background
        self._queue: deque[ServerEvent] = deque()
        self._condition = threading.Condition()
        self._flush_lock = threading.Lock()
        self._flags_lock = threading.Lock()
        self._closed_lock = threading.Lock()
        self._stop = threading.Event()
        self._closed = False
        self._dropped = 0
        self._flags: dict[str, LocalFlag] | None = None
        self._exposed: dict[str, str] = {}
        self._delay: Callable[[float], None] = time.sleep
        self._flush_worker: threading.Thread | None = None
        self._flag_worker: threading.Thread | None = None
        if background:
            self._flush_worker = threading.Thread(target=self._flush_loop, name="reapdeep-flush", daemon=True)
            self._flush_worker.start()
        atexit.register(self.close)

    @property
    def queued_events(self) -> int:
        with self._condition:
            return len(self._queue)

    @property
    def dropped_events(self) -> int:
        with self._condition:
            return self._dropped

    @property
    def flags_loaded(self) -> bool:
        with self._flags_lock:
            return self._flags is not None

    def capture(
        self,
        event_name: str,
        distinct_id: str,
        properties: Mapping[str, Any] | None = None,
        timestamp: datetime | date | str | None = None,
        event_id: str | None = None,
        groups: Mapping[str, str] | None = None,
    ) -> None:
        if not event_name:
            raise ValueError("event_name is required")
        if not distinct_id:
            raise ValueError("distinct_id is required")
        event = ServerEvent(
            event_name,
            distinct_id,
            properties,
            timestamp if timestamp is not None else datetime.now(timezone.utc),
            event_id if event_id is not None else _new_event_id(),
            groups,
        )
        with self._condition:
            if len(self._queue) >= self.options.max_queue_size:
                self._dropped += 1
                return
            self._queue.append(event)
            if len(self._queue) >= self.options.batch_size:
                self._condition.notify()

    def identify(self, distinct_id: str, anonymous_id: str | None = None, set: Mapping[str, Any] | None = None) -> None:
        properties: dict[str, Any] = {}
        if anonymous_id and anonymous_id != distinct_id:
            properties["$anon_distinct_id"] = anonymous_id
        if set:
            properties["$set"] = set
        self.capture("$identify", distinct_id, properties)

    def set_person_properties(
        self,
        distinct_id: str,
        set: Mapping[str, Any] | None = None,
        set_once: Mapping[str, Any] | None = None,
        unset: Iterable[str] | None = None,
    ) -> None:
        properties: dict[str, Any] = {}
        if set:
            properties["$set"] = set
        if set_once:
            properties["$set_once"] = set_once
        names = list(unset) if unset is not None else []
        if names:
            properties["$unset"] = names
        if properties:
            self.capture("$set", distinct_id, properties)

    def group_identify(
        self,
        distinct_id: str,
        group_type: str,
        group_key: str,
        properties: Mapping[str, Any] | None = None,
        timestamp: datetime | date | str | None = None,
        event_id: str | None = None,
    ) -> None:
        if not distinct_id:
            raise ValueError("distinct_id is required")
        if not group_type:
            raise ValueError("group_type is required")
        if not group_key:
            raise ValueError("group_key is required")
        values: dict[str, Any] = {"$group_type": group_type, "$group_key": group_key}
        if properties:
            values["$group_set"] = properties
        self.capture("$groupidentify", distinct_id, values, timestamp, event_id, {group_type: group_key})

    def flush(self) -> None:
        with self._flush_lock:
            failures: list[ReapDeepError] = []
            while True:
                with self._condition:
                    if not self._queue:
                        break
                    batch = [self._queue.popleft() for _ in range(min(self.options.batch_size, len(self._queue)))]
                try:
                    self._send_batch(batch)
                except ReapDeepError as error:
                    with self._condition:
                        self._dropped += len(batch)
                    failures.append(error)
            if failures:
                raise ReapDeepError(
                    f"{len(failures)} batch(es) could not be sent and were dropped: {failures[0]}",
                    failures[0].status_code,
                )

    def import_events(self, events: Iterable[ServerEvent]) -> ImportResult:
        total = ImportResult()
        chunk: list[ServerEvent] = []
        for event in events:
            chunk.append(event)
            if len(chunk) < MAX_IMPORT_BATCH:
                continue
            total = total.add(self._send_import(chunk))
            chunk = []
        if chunk:
            total = total.add(self._send_import(chunk))
        return total

    def load_flags(self) -> None:
        request = Request(self._flags_url, method="GET", headers={"Authorization": f"Bearer {self.options.server_key}"})
        try:
            with urlopen(request, timeout=30) as response:
                body = response.read().decode("utf-8")
        except HTTPError as error:
            text = error.read().decode("utf-8", "replace")
            error.close()
            raise ReapDeepError(f"Loading feature flags failed: {error.code} {_short(text)}", error.code) from error
        except (URLError, TimeoutError, OSError) as error:
            raise ReapDeepError(f"Loading feature flags failed: {error}") from error
        document = json.loads(body)
        flags = {flag.key: flag for flag in LocalFlag.parse_definitions(document)}
        with self._flags_lock:
            self._flags = flags
        if self._background and self._flag_worker is None:
            self._flag_worker = threading.Thread(target=self._flag_loop, name="reapdeep-flags", daemon=True)
            self._flag_worker.start()

    def get_flag(self, key: str, distinct_id: str, person_properties: Mapping[str, Any] | None = None) -> FlagValue | None:
        with self._flags_lock:
            flags = self._flags
        if flags is None or key not in flags:
            return None
        value = flags[key].evaluate(distinct_id, _flag_properties(person_properties))
        if self.options.send_flag_exposures:
            self._expose(key, distinct_id, value)
        return value

    def is_enabled(self, key: str, distinct_id: str, person_properties: Mapping[str, Any] | None = None) -> bool:
        value = self.get_flag(key, distinct_id, person_properties)
        return value is not None and value.enabled

    def get_all_flags(self, distinct_id: str, person_properties: Mapping[str, Any] | None = None) -> dict[str, FlagValue]:
        with self._flags_lock:
            flags = self._flags
        if flags is None:
            return {}
        properties = _flag_properties(person_properties)
        return {key: flag.evaluate(distinct_id, properties) for key, flag in flags.items()}

    def close(self) -> None:
        with self._closed_lock:
            if self._closed:
                return
            self._closed = True
        self._stop.set()
        with self._condition:
            self._condition.notify_all()
        current = threading.current_thread()
        for worker in (self._flush_worker, self._flag_worker):
            if worker is not None and worker is not current:
                worker.join(timeout=5)
        try:
            self.flush()
        except Exception as error:
            self._report(error)

    def shutdown(self) -> None:
        self.close()

    def __enter__(self) -> "ReapDeep":
        return self

    def __exit__(self, exc_type: object, exc: object, traceback: object) -> None:
        self.close()

    def _send_import(self, events: list[ServerEvent]) -> ImportResult:
        payload = _batch_body(events)
        key = "import-" + hashlib.sha256(payload).hexdigest()
        prepared = [event if event.event_id is not None else replace(event, event_id=_new_event_id()) for event in events]
        return self._send_batch(prepared, key)

    def _send_batch(self, events: Iterable[ServerEvent], idempotency_key: str | None = None) -> ImportResult:
        body = _batch_body(events)
        key = idempotency_key if idempotency_key is not None else "batch-" + hashlib.sha256(body).hexdigest()
        last_error: ReapDeepError | None = None
        for attempt in range(1, self.options.max_attempts + 1):
            retry_after: str | None = None
            try:
                request = Request(
                    self._batch_url,
                    data=body,
                    method="POST",
                    headers={
                        "Authorization": f"Bearer {self.options.server_key}",
                        "Content-Type": "application/json",
                        IDEMPOTENCY_HEADER: key,
                    },
                )
                with urlopen(request, timeout=30) as response:
                    text = response.read().decode("utf-8")
                    replayed = response.headers.get(REPLAY_HEADER, "").lower() == "true"
                    return self._parse_result(text, replayed)
            except HTTPError as error:
                text = error.read().decode("utf-8", "replace")
                retry_after = error.headers.get("Retry-After") if error.headers else None
                error.close()
                if not _transient(error.code):
                    raise ReapDeepError(f"Ingestion rejected the batch: {error.code} {_short(text)}", error.code) from error
                last_error = ReapDeepError(f"Ingestion rejected the batch: {error.code} {_short(text)}", error.code)
            except (URLError, TimeoutError, OSError) as error:
                last_error = ReapDeepError(f"Ingestion did not accept the batch: {error}")
            if attempt >= self.options.max_attempts:
                status = last_error.status_code if last_error is not None else None
                raise ReapDeepError(f"Ingestion did not accept the batch after {attempt} attempts", status) from last_error
            self._delay(_retry_delay(retry_after, attempt))

    @staticmethod
    def _parse_result(text: str, replayed: bool) -> ImportResult:
        document = json.loads(text)
        return ImportResult(
            int(document["accepted"]),
            int(document["rejected"]),
            int(document["duplicates"]),
            1 if replayed else 0,
        )

    def _expose(self, key: str, distinct_id: str, value: FlagValue) -> None:
        response = value.variant if value.variant is not None else ("true" if value.enabled else "false")
        cache_key = key + "\n" + distinct_id
        with self._flags_lock:
            if self._exposed.get(cache_key) == response:
                return
            if len(self._exposed) >= MAX_EXPOSURES:
                self._exposed.clear()
            self._exposed[cache_key] = response
        self.capture(
            "$feature_flag_called",
            distinct_id,
            {"$feature_flag": key, "$feature_flag_response": value.variant if value.variant is not None else value.enabled},
        )

    def _flush_loop(self) -> None:
        while not self._stop.is_set():
            with self._condition:
                if len(self._queue) < self.options.batch_size:
                    self._condition.wait(self.options.flush_interval)
            if self._stop.is_set():
                return
            try:
                self.flush()
            except Exception as error:
                self._report(error)

    def _flag_loop(self) -> None:
        while not self._stop.wait(self.options.flag_refresh_interval):
            try:
                self.load_flags()
            except Exception as error:
                self._report(error)

    def _report(self, error: BaseException) -> None:
        if self.options.on_error is not None:
            try:
                self.options.on_error(error)
            except Exception:
                pass
