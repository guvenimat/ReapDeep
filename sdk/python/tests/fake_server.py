import json
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Any, Callable


class FakeServer:
    def __init__(self) -> None:
        self.requests: list[dict[str, Any]] = []
        self.responses: list[tuple[int, dict[str, Any] | str, dict[str, str]]] = []
        self.definitions: dict[str, Any] = {"flags": []}
        self.definitions_status = 200
        self.auto_batch = True
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def do_GET(self) -> None:
                owner.requests.append({"method": "GET", "path": self.path, "headers": dict(self.headers), "body": ""})
                if self.path == "/flags/definitions":
                    owner._respond(self, owner.definitions_status, owner.definitions if owner.definitions_status == 200 else "error")
                else:
                    owner._respond(self, 404, {"error": "not found"})

            def do_POST(self) -> None:
                length = int(self.headers.get("Content-Length", "0"))
                body = self.rfile.read(length).decode("utf-8") if length else ""
                owner.requests.append({"method": "POST", "path": self.path, "headers": dict(self.headers), "body": body})
                if owner.responses:
                    status, payload, headers = owner.responses.pop(0)
                    owner._respond(self, status, payload, headers)
                elif owner.auto_batch and self.path == "/batch":
                    document = json.loads(body)
                    count = len(document.get("batch", []))
                    owner._respond(self, 202, {"accepted": count, "rejected": 0, "duplicates": 0})
                else:
                    owner._respond(self, 404, {"error": "not found"})

            def log_message(self, format: str, *args: object) -> None:
                pass

        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.thread = threading.Thread(target=self.httpd.serve_forever, daemon=True)

    @property
    def url(self) -> str:
        return f"http://127.0.0.1:{self.httpd.server_port}"

    def start(self) -> "FakeServer":
        self.thread.start()
        return self

    def stop(self) -> None:
        self.httpd.shutdown()
        self.httpd.server_close()
        self.thread.join(timeout=5)

    def batch_requests(self) -> list[dict[str, Any]]:
        return [request for request in self.requests if request["path"] == "/batch"]

    def _respond(self, handler: BaseHTTPRequestHandler, status: int, payload: dict[str, Any] | str, headers: dict[str, str] | None = None) -> None:
        body = payload.encode("utf-8") if isinstance(payload, str) else json.dumps(payload).encode("utf-8")
        handler.send_response(status)
        handler.send_header("Content-Type", "application/json")
        handler.send_header("Content-Length", str(len(body)))
        for name, value in (headers or {}).items():
            handler.send_header(name, value)
        handler.end_headers()
        handler.wfile.write(body)
