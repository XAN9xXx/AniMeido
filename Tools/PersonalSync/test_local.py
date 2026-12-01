"""Local HTTP acceptance. Starts an isolated receiver with a temporary database."""
from contextlib import closing
import re
import sqlite3
import json
import os
import pathlib
import socket
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

def exercise(dll, directory):
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    base = f"http://127.0.0.1:{port}"
    db = str(pathlib.Path(directory, "sync.sqlite"))
    def call(path, payload=None, token=None):
        headers = {"Content-Type": "application/json"}
        if token:
            headers["Authorization"] = "Bearer " + token
        data = None if payload is None else json.dumps(payload).encode()
        request = urllib.request.Request(base + path, data, headers)
        try:
            with urllib.request.urlopen(request, timeout=3) as res:
                raw = res.read()
                return res.status, json.loads(raw) if raw else None
        except urllib.error.HTTPError as exc:
            return exc.code, None
    def start():
        proc = subprocess.Popen(["dotnet", dll, "--port", str(port), "--db", db], stdout=subprocess.DEVNULL)
        try:
            for _ in range(120):
                if proc.poll() is not None:
                    raise RuntimeError("receiver exited")
                try:
                    if call("/state")[0] == 401: return proc
                except OSError:
                    time.sleep(.1)
            raise RuntimeError("receiver did not start")
        except BaseException:
            proc.terminate()
            proc.wait()
            raise
    proc = start()
    try:
        _, a = call("/spaces", {"name":"测试电脑"})
        token = a["token"]
        _, invite = call("/invites", {}, token)
        assert re.fullmatch(r"[0-9]{6}", invite["code"]), "expected six decimal digits"
        with closing(sqlite3.connect(db)) as con, con:
            con.execute("UPDATE invites SET expires=0")
        assert call("/join", invite)[0] == 404
        _, invite = call("/invites", {}, token)
        _, replacement = call("/invites", {}, token)
        assert replacement != invite
        assert call("/join", invite)[0] == 404
        invite = replacement
        status, b = call("/join", dict(invite, name="测试手机"))
        assert status == 200
        assert call("/join", invite)[0] != 200
        space = call("/state", token=token)[1]["space"]
        state = {"space":space, "revision":0, "works":{"12":{"mark":1,"rating":7.5}}}
        assert call("/state", state, token)[0] == 200
        assert call("/state", state, b["token"])[0] == 409
        bad = {"space":space, "revision":1, "works":{"12":{"rating":7.4}}}
        assert call("/state", bad, token)[0] == 400
        proc.terminate()
        proc.wait()
        proc = start()
        code, snapshot = call("/state", token=b["token"])
        assert code == 200 and snapshot == dict(state, revision=1)
        _, other = call("/spaces", {})
        ephemeral = call("/state", token=other["token"])[1]
        assert ephemeral["works"] == {}
        assert call("/state", state, other["token"])[0] == 409
        members = call("/devices", token=token)[1]
        assert sorted(m["name"] for m in members) == ["测试手机", "测试电脑"]
        assert next(m for m in members if m["current"])["name"] == "测试电脑"
        lost = next(m["id"] for m in members if not m["current"])
        assert call("/devices/revoke", {"id":lost}, other["token"])[0] == 404
        _, pending = call("/invites", {}, b["token"])
        assert call("/devices/revoke", {"id":lost}, token)[0] == 200
        assert call("/join", pending)[0] != 200
        assert len(call("/devices", token=token)[1]) == 1
        assert call("/disconnect", {}, other["token"])[0] == 200
        with closing(sqlite3.connect(db)) as con:
            assert not con.execute("SELECT 1 FROM spaces WHERE publicId=?", (ephemeral["space"],)).fetchone(), "last disconnect must remove that space"
            # Another space writing must not block reading this snapshot.
            con.execute("BEGIN IMMEDIATE")
            assert call("/state", token=token)[1] == snapshot
            assert call("/devices", token=token)[0] == 200
        assert call("/state", token=b["token"])[0] == 401
        assert call("/state", token=token)[1] == snapshot
        assert call("/recovery-code", {"code":"unused"}, token)[0] == 404
        assert call("/recover", {"code":"unused"})[0] == 404
        # The old receiver stored recovery verifiers alongside valid device credentials.
        with closing(sqlite3.connect(db)) as con, con:
            con.execute("CREATE TABLE IF NOT EXISTS recovery_codes(space INTEGER PRIMARY KEY, verifier TEXT UNIQUE)")
            con.execute("INSERT INTO recovery_codes VALUES (1,'unused')")
        proc.terminate()
        proc.wait()
        proc = start()
        assert call("/state", token=token)[1] == snapshot
        assert call("/devices", token=token)[1][0]["current"]
        with closing(sqlite3.connect(db)) as con, con:
            assert not con.execute("SELECT 1 FROM sqlite_master WHERE name='recovery_codes'").fetchone()
        # A full pairing window blocks new issuers, not replacement of an existing code.
        group = [call("/spaces", {})[1]["token"] for _ in range(9)]
        for issuer in group[:8]:
            assert call("/invites", {}, issuer)[0] == 200
        assert call("/invites", {}, group[8])[0] == 429
        assert call("/invites", {}, group[0])[0] == 200
        assert call("/disconnect", {}, group[0])[0] == 200
        assert call("/invites", {}, group[8])[0] == 200
        for issuer in group[1:]:
            assert call("/disconnect", {}, issuer)[0] == 200
        # Fill synthetic members locally; a code issued before the space filled cannot bypass its limit.
        _, issued = call("/invites", {}, token)
        with closing(sqlite3.connect(db)) as con, con:
            sid, = con.execute("SELECT id FROM spaces WHERE publicId=?", (space,)).fetchone()
            con.executemany("INSERT INTO devices(key,space) VALUES (?,?)", ((f"test{i}", sid) for i in range(15)))
        assert call("/invites", {}, token)[0] == 409
        assert call("/join", issued)[0] == 409
        with closing(sqlite3.connect(db)) as con, con:
            con.execute("DELETE FROM devices WHERE key LIKE 'test%'")
        assert call("/join", issued)[0] == 200
        proc.terminate()
        proc.wait()
        proc = start()
        # Exhaust the local join budget without touching ordinary authenticated sync.
        for _ in range(10):
            assert call("/join", {"code":"000000"})[0] == 404
        assert call("/join", {"code":"000000"})[0] == 429
        for _ in range(30):
            assert call("/spaces", {})[0] == 200
        assert call("/spaces", {})[0] == 429
        assert call("/state", token=token)[1] == snapshot
        proc.terminate()
        proc.wait()
        proc = start()
        with closing(sqlite3.connect(db)) as con, con:
            existing, = con.execute("SELECT COUNT(*) FROM spaces").fetchone()
            con.executemany("INSERT INTO spaces(publicId) VALUES (?)", ((f"temp{i}",) for i in range(1024-existing)))
        assert call("/spaces", {})[0] == 503
        assert call("/state", token=token)[1] == snapshot
        with closing(sqlite3.connect(db)) as con, con:
            con.execute("DELETE FROM spaces WHERE publicId LIKE 'temp%'")
        root = pathlib.Path(__file__).resolve().parents[2]
        subprocess.run(["dotnet", "test", str(root / "AniMeido.Plugin.Base.Core.Tests"),
                        "--no-restore", "--filter", "FullyQualifiedName~LocalDeviceSyncTests", "-v:q"],
                       env=dict(os.environ, ANIMEIDO_TEST_SYNC_PORT=str(port)), check=True)
    finally:
        proc.terminate()
        proc.wait()

if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as folder:
        exercise(sys.argv[1], folder)
    print("PASS: pairing, single use, private spaces, half rating, stale preview, restart, disconnect")
