"""Exercise the public HTTPS route with synthetic events, then remove only those events."""

import argparse
import json
import sqlite3
import subprocess
import urllib.error
import urllib.request
import uuid
from pathlib import Path


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--local", action="store_true")
    parser.add_argument("--check-id")
    args = parser.parse_args()
    token = Path("/etc/ersoft-whatsapp.env").read_text().strip().partition("=")[2]
    public_url = "https://temasre.shop/webhooks/netgsm/whatsapp/" + token
    url = ("http://127.0.0.1:9081" if args.local else "https://temasre.shop") + "/webhooks/netgsm/whatsapp/" + token
    test_id = "ersoft-webhook-deploy-test-" + uuid.uuid4().hex
    database = "/var/lib/ersoft-whatsapp/events.sqlite3"
    if args.check_id:
        assert args.check_id.startswith("ersoft-webhook-deploy-test-")
        test_id = args.check_id
        with sqlite3.connect(database) as connection:
            rows = connection.execute("SELECT kind,status FROM events WHERE message_id=?", (test_id,)).fetchall()
            assert len(rows) == 6, rows
            assert sorted(status for kind, status in rows if kind == "status") == ["delivered", "failed", "read", "sent"]
            assert {kind for kind, _ in rows} == {"incoming", "outgoing", "status"}
            connection.execute("DELETE FROM events WHERE message_id=?", (test_id,))
        print(json.dumps({"persisted_after_restart": True, "synthetic_events_verified_and_removed": len(rows)}))
        return

    def post(event, target=url, raw=False):
        body = event if raw else json.dumps(event).encode()
        request = urllib.request.Request(target, data=body, headers={"Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(request, timeout=15) as response:
                return response.status, json.load(response)
        except urllib.error.HTTPError as error:
            return error.code, json.load(error)

    try:
        incoming = {"id": test_id, "from_user_id": "TR.WEBHOOK_DEPLOY_TEST", "timestamp": "1797062486", "type": "text", "text": {"body": "Synthetic webhook connectivity test"}}
        assert post(incoming) == (200, {"ok": True, "duplicate": False})
        assert post(incoming) == (200, {"ok": True, "duplicate": True})
        assert post({"id": test_id, "to": "TR.WEBHOOK_DEPLOY_TEST", "type": "template"})[0] == 200
        for status in ["sent", "delivered", "read", "failed"]:
            assert post({"id": test_id, "status": status, "timestamp": "1797062487"})[0] == 200
        assert post(incoming, target=url + "invalid")[0] == 404
        assert post(b"{", raw=True)[0] == 400
        subprocess.run(["systemctl", "restart", "ersoft-whatsapp-webhook.service"], check=True)
        with sqlite3.connect(database) as connection:
            rows = connection.execute("SELECT kind,status FROM events WHERE message_id=?", (test_id,)).fetchall()
            assert len(rows) == 6, rows
            assert sorted(status for kind, status in rows if kind == "status") == ["delivered", "failed", "read", "sent"]
            assert {kind for kind, _ in rows} == {"incoming", "outgoing", "status"}
        print(json.dumps({"ok": True, "transport": "loopback" if args.local else "public_https", "post_status": 200, "duplicates_saved_once": True, "wrong_token": 404, "invalid_json": 400, "persisted_after_restart": True, "synthetic_events": 6}))
    finally:
        with sqlite3.connect(database) as connection:
            connection.execute("DELETE FROM events WHERE message_id=?", (test_id,))
    print("Webhook URL: " + public_url)


if __name__ == "__main__":
    main()
