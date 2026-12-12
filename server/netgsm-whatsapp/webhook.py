"""Durable receiver for the Netgsm WhatsApp portal's POST notifications."""

import hashlib
import hmac
import json
import logging
import os
import sqlite3
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlsplit

PREFIX = "/webhooks/netgsm/whatsapp/"
MAX_BODY = 1024 * 1024


class EventStore:
    def __init__(self, database):
        self.database = str(database)
        with self.connect() as connection:
            connection.execute("PRAGMA journal_mode=WAL")
            connection.execute("""CREATE TABLE IF NOT EXISTS events (
                event_key TEXT PRIMARY KEY, received_at TEXT NOT NULL,
                kind TEXT NOT NULL, message_id TEXT NOT NULL, status TEXT NOT NULL,
                payload TEXT NOT NULL)""")
            connection.execute("CREATE INDEX IF NOT EXISTS events_message ON events(message_id, received_at)")

    def connect(self):
        connection = sqlite3.connect(self.database, timeout=3)
        connection.execute("PRAGMA synchronous=FULL")
        return connection

    def save(self, event):
        payload = json.dumps(event, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False)
        message_id = event.get("id")
        if not isinstance(message_id, str) or not message_id or len(message_id) > 1024:
            raise ValueError("Message id is required")
        status = event.get("status", "")
        if not isinstance(status, str):
            raise ValueError("Status must be a string")
        kind = "status" if status else "incoming" if event.get("from_user_id") or not event.get("to") else "outgoing"
        key = hashlib.sha256(payload.encode("utf-8")).hexdigest()
        with self.connect() as connection:
            inserted = connection.execute(
                "INSERT OR IGNORE INTO events VALUES (?,?,?,?,?,?)",
                (key, datetime.now(timezone.utc).isoformat(), kind, message_id, status, payload),
            ).rowcount
        return inserted == 1


def reject_constant(value):
    raise ValueError("Non-JSON number")


class WebhookHandler(BaseHTTPRequestHandler):
    server_version = "ERSoftWebhook"
    sys_version = ""

    def setup(self):
        super().setup()
        self.connection.settimeout(10)

    def log_message(self, format, *args):
        # The request path contains a credential; never put it or message bodies in logs.
        pass

    def reply(self, status, payload):
        body = json.dumps(payload).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(body)
        self.close_connection = True

    def authorized(self):
        path = urlsplit(self.path).path.rstrip("/")
        return hmac.compare_digest(path.encode("utf-8"), (PREFIX + self.server.webhook_token).encode("utf-8"))

    def do_GET(self):
        if self.path != "/health" and not self.authorized():
            self.reply(404, {"ok": False})
            return
        self.reply(200, {"ok": True, "service": "netgsm-whatsapp-webhook"})

    def do_POST(self):
        if not self.authorized():
            self.reply(404, {"ok": False})
            return
        if self.headers.get_content_type() != "application/json":
            self.reply(415, {"ok": False, "error": "application/json required"})
            return
        try:
            if self.headers.get("Transfer-Encoding"):
                raise ValueError()
            length = int(self.headers.get("Content-Length", "-1"))
            if length < 1:
                raise ValueError()
        except ValueError:
            self.reply(400, {"ok": False, "error": "Content-Length required"})
            return
        if length > MAX_BODY:
            self.reply(413, {"ok": False})
            return
        try:
            raw = self.rfile.read(length)
            if len(raw) != length:
                raise ValueError()
            event = json.loads(raw.decode("utf-8-sig"), parse_constant=reject_constant)
            if not isinstance(event, dict):
                raise ValueError()
            inserted = self.server.event_store.save(event)
        except (ValueError, UnicodeError, RecursionError):
            self.reply(400, {"ok": False, "error": "Invalid notification"})
            return
        except (sqlite3.Error, OSError):
            logging.error("Notification could not be persisted")
            self.reply(503, {"ok": False, "error": "Storage unavailable"})
            return
        # Acknowledge only after the transaction is committed to disk.
        self.reply(200, {"ok": True, "duplicate": not inserted})


def create_server(address, token, database):
    if len(token) < 32 or not token.isascii() or not token.isalnum():
        raise ValueError("A strong alphanumeric webhook token is required")
    server = ThreadingHTTPServer(address, WebhookHandler)
    server.webhook_token = token
    server.event_store = EventStore(database)
    return server


if __name__ == "__main__":
    os.umask(0o077)
    state = Path(os.environ.get("STATE_DIRECTORY", "/var/lib/ersoft-whatsapp"))
    state.mkdir(parents=True, exist_ok=True)
    server = create_server(("127.0.0.1", 9081), os.environ["WHATSAPP_WEBHOOK_TOKEN"], state / "events.sqlite3")
    logging.warning("Netgsm WhatsApp webhook listening on loopback port 9081")
    server.serve_forever()
