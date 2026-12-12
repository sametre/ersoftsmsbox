import http.client
import json
import sqlite3
import tempfile
import threading
import unittest
from pathlib import Path

from webhook import PREFIX, create_server


class WebhookTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.database = Path(self.directory.name) / "events.sqlite3"
        self.token = "test" * 16
        self.server = create_server(("127.0.0.1", 0), self.token, self.database)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join()
        self.directory.cleanup()

    def request(self, event, path=None, raw=False):
        connection = http.client.HTTPConnection(*self.server.server_address, timeout=3)
        body = event if raw else json.dumps(event)
        connection.request("POST", path or PREFIX + self.token, body, {"Content-Type": "application/json"})
        response = connection.getresponse()
        status, result = response.status, json.loads(response.read())
        connection.close()
        return status, result

    def test_incoming_and_all_delivery_states_survive_reopening(self):
        self.assertEqual(200, self.request({"id": "incoming-test", "from_user_id": "TR.test", "type": "text", "text": {"body": "Merhaba"}})[0])
        for status in ["sent", "delivered", "read", "failed"]:
            self.assertEqual(200, self.request({"id": "outgoing-test", "status": status, "timestamp": "1797062486"})[0])
        with sqlite3.connect(self.database) as connection:
            self.assertEqual(5, connection.execute("SELECT COUNT(*) FROM events").fetchone()[0])
            self.assertEqual("incoming", connection.execute("SELECT kind FROM events WHERE message_id='incoming-test'").fetchone()[0])
            self.assertEqual(4, connection.execute("SELECT COUNT(*) FROM events WHERE kind='status'").fetchone()[0])

    def test_reordered_duplicate_is_acknowledged_once(self):
        self.assertFalse(self.request({"id": "test", "status": "delivered"})[1]["duplicate"])
        self.assertTrue(self.request('{"status":"delivered","id":"test"}', raw=True)[1]["duplicate"])
        with sqlite3.connect(self.database) as connection:
            self.assertEqual(1, connection.execute("SELECT COUNT(*) FROM events").fetchone()[0])

    def test_wrong_token_and_bad_payload_are_not_saved(self):
        self.assertEqual(404, self.request({"id": "test"}, PREFIX + "wrong")[0])
        for value in ["{", "[]", '{"status":"read"}', '{"id":"test","value":NaN}']:
            self.assertEqual(400, self.request(value, raw=True)[0])
        with sqlite3.connect(self.database) as connection:
            self.assertEqual(0, connection.execute("SELECT COUNT(*) FROM events").fetchone()[0])

    def test_disk_failure_is_not_acknowledged(self):
        self.server.event_store.database = str(Path(self.directory.name) / "missing" / "events.sqlite3")
        self.assertEqual(503, self.request({"id": "test", "status": "delivered"})[0])


if __name__ == "__main__":
    unittest.main()
