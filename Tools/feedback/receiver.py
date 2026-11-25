"""反馈收件箱；仅监听回环地址，不提供文件下载或管理接口。"""
import argparse
import base64
import binascii
from contextlib import closing
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import sqlite3
import time
import uuid

MAX_BODY = 3 * 1024 * 1024
MAX_IMAGE = 2 * 1024 * 1024
MAX_LOG = 64 * 1024
MAX_DB_PAGES = 65536  # 生产空库默认 4 KiB 一页，256 MiB 后拒绝新增。
IMAGE_HEADERS = {
    ".png": (b"\x89PNG\r\n\x1a\n",),
    **{ext: (b"\xff\xd8\xff",) for ext in (".jpg", ".jpeg", ".jfif")},
    ".gif": (b"GIF87a", b"GIF89a"), ".bmp": (b"BM",), ".webp": (b"RIFF",),
    **{ext: (b"II*\0", b"MM\0*") for ext in (".tif", ".tiff")},
}


def validate(draft):
    if not isinstance(draft, dict) or set(draft) != {"requestId", "category", "description", "attachments"}:
        raise ValueError()
    key = draft["requestId"]
    if not isinstance(key, str) or str(uuid.UUID(key)) != key:
        raise ValueError()
    desc = draft["description"]
    if draft["category"] not in ("problem", "idea") or not isinstance(desc, str) or not desc.strip() or len(desc) > 4000:
        raise ValueError()
    files = draft["attachments"]
    if not isinstance(files, list) or len(files) > 2:
        raise ValueError()
    kinds = set()
    for file in files:
        if not isinstance(file, dict) or set(file) != {"name", "data"}:
            raise ValueError()
        name = file["name"]
        if not isinstance(name, str) or not 1 <= len(name) <= 255 or any(c in '/\\:' or ord(c) < 32 for c in name):
            raise ValueError()
        if not isinstance(file["data"], str):
            raise ValueError()
        data = base64.b64decode(file["data"], validate=True)
        ext = Path(name).suffix.lower()
        if ext in IMAGE_HEADERS:
            kind = "image"
            if not data.startswith(IMAGE_HEADERS[ext]) or len(data) > MAX_IMAGE:
                raise ValueError()
            if ext == ".webp" and data[8:12] != b"WEBP":
                raise ValueError()
        else:
            kind = "log"
            if not 0 < len(data) <= MAX_LOG:
                raise ValueError()
            encoding = "utf-16" if data.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig"
            if any(ord(c) < 32 and c not in "\r\n\t\x1b" for c in data.decode(encoding)):
                raise ValueError()
        if kind in kinds:
            raise ValueError()
        kinds.add(kind)
    return key, json.dumps(draft, sort_keys=True, separators=(",", ":"))


def receive(path, draft):
    key, payload = validate(draft)
    with closing(sqlite3.connect(path)) as db, db:
        db.execute(f"pragma max_page_count={MAX_DB_PAGES}")
        db.execute("begin immediate")
        row = db.execute("select receipt, payload from feedback where request_id=?", (key,)).fetchone()
        if row:
            return (200, {"receipt": row[0]}) if row[1] == payload else (409, {})
        now = int(time.time())
        if db.execute("select count(*) from feedback where created>?", (now - 60,)).fetchone()[0] >= 5:
            return 429, {}
        receipt = "FB-" + uuid.uuid4().hex
        db.execute("insert into feedback values(?,?,?,?)", (key, receipt, now, payload))
        return 201, {"receipt": receipt}


class Handler(BaseHTTPRequestHandler):
    timeout = 5

    def do_POST(self):
        if self.path != "/v1/feedback":
            return self.reply(404, {})
        if self.headers.get("Origin") or self.headers.get_content_type() != "application/json":
            return self.reply(415, {})
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 0 < length <= MAX_BODY:
                return self.reply(413, {})
            body = self.rfile.read(length)
            if len(body) != length:
                return self.reply(400, {})
            status, response = receive(self.server.db_path, json.loads(body.decode("utf-8")))
        except (ValueError, binascii.Error, RecursionError):
            status, response = 400, {}
        except sqlite3.Error:
            status, response = 503, {}
        self.reply(status, response)

    def reply(self, status, data):
        body = json.dumps(data).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, fmt, *args):
        pass


def make_server(db_path, port):
    db_path.parent.mkdir(parents=True, exist_ok=True)
    with closing(sqlite3.connect(db_path)) as db, db:
        db.execute("create table if not exists feedback(request_id text primary key, receipt text unique not null, created integer not null, payload text not null)")
        db.execute("create index if not exists feedback_time on feedback(created)")
    server = HTTPServer(("127.0.0.1", port), Handler)
    server.db_path = db_path
    return server


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--db", type=Path, required=True)
    parser.add_argument("--port", type=int, default=18764)
    args = parser.parse_args()
    with make_server(args.db.resolve(), args.port) as server:
        print(f"Feedback receiver: http://127.0.0.1:{server.server_port}/v1/feedback", flush=True)
        server.serve_forever()
