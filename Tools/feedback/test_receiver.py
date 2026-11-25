import base64
from contextlib import closing
import http.client
import json
from pathlib import Path
import sqlite3
import tempfile
import threading
import unittest
import uuid

from receiver import make_server, validate


class ReceiverTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.db = Path(tmp.name) / "inbox.sqlite"
        self.server = make_server(self.db, 0)
        self.addCleanup(self.server.server_close)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.addCleanup(self.server.shutdown)

    def draft(self, files=None):
        return dict(requestId=str(uuid.uuid4()), category="problem", description="合成问题", attachments=files or [])

    def post(self, data):
        with closing(http.client.HTTPConnection(*self.server.server_address, timeout=3)) as con:
            con.request("POST", "/v1/feedback", json.dumps(data).encode(), {"Content-Type": "application/json"})
            res = con.getresponse()
            return res.status, json.load(res)

    def test_full_inbox_refuses_new_content_without_losing_existing_receipts(self):
        from unittest.mock import patch
        draft = self.draft()
        status, receipt = self.post(draft)
        self.assertEqual(201, status)
        with patch("receiver.MAX_DB_PAGES", 1):
            large = self.draft([dict(name="test.log", data=base64.b64encode(b"x" * 65536).decode())])
            self.assertEqual(503, self.post(large)[0])
            self.assertEqual((200, receipt), self.post(draft))

    def test_retry_returns_same_receipt_and_does_not_spend_quota(self):
        draft = self.draft()
        status, first = self.post(draft)
        self.assertEqual(201, status)
        for _ in range(6):
            self.assertEqual((200, first), self.post(draft))
        self.assertEqual(409, self.post(dict(draft, description="不同的正文"))[0])
        for _ in range(4):
            self.assertEqual(201, self.post(self.draft())[0])
        self.assertEqual(429, self.post(self.draft())[0])

    def test_image_signatures_and_text_logs_with_arbitrary_extensions(self):
        def file(name, data):
            return dict(name=name, data=base64.b64encode(data).decode())
        for name, header in [("x.JFIF", b"\xff\xd8\xff"), ("x.webp", b"RIFF1234WEBP"), ("x.gif", b"GIF89a"),
                             ("x.bmp", b"BM"), ("x.tif", b"II*\0"), ("x.TIFF", b"MM\0*")]:
            with self.subTest(name=name):
                validate(self.draft([file(name, header), file("run.log.1", "合成".encode("utf-16"))]))
                with self.assertRaises(ValueError):
                    validate(self.draft([file(name, b"ordinary text")]))
        for name in ("output", "test.jsonl", "stderr.err"):
            validate(self.draft([file(name, b"line 1\nline 2")]))
        for content in (b"bin\x00ary", b"\xff\xfe\x32", b"\x03\x04", b"\xff\xff"):
            with self.assertRaises(ValueError):
                validate(self.draft([file("output", content)]))

    def test_opt_in_files_saved_together_and_rejected_input_leaves_no_record(self):
        log = dict(name="例子.log", data=base64.b64encode("合成日志".encode()).decode())
        self.assertEqual(201, self.post(self.draft([log]))[0])
        for bad in [dict(log, name="../例子.log"), dict(log, name="x.png"), dict(log, data="!"),
                    dict(log, data=base64.b64encode(b"x" * 65537).decode())]:
            self.assertEqual(400, self.post(self.draft([bad]))[0])
        self.assertEqual(400, self.post(dict(self.draft(), description=" "))[0])
        self.assertEqual(400, self.post(dict(self.draft(), description="a"*4001))[0])
        with closing(sqlite3.connect(self.db)) as db:
            rows = db.execute("select payload from feedback").fetchall()
        self.assertEqual(1, len(rows))
        self.assertEqual([log], json.loads(rows[0][0])["attachments"])
