"""Local HTTP acceptance. Starts an isolated receiver with a temporary database."""
import hashlib
import secrets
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
        assert call("/state", token=other["token"])[1]["works"] == {}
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
        assert call("/state", token=b["token"])[0] == 401
        assert call("/state", token=token)[1] == snapshot
        # Recovery replaces device access, not the library. A lost response must not strand the space.
        previous = secrets.token_hex(16).upper()
        active = secrets.token_hex(16).upper()
        new_device = secrets.token_hex(32).upper()
        claim = {"code":active, "deviceKey":hashlib.sha256(new_device.encode()).hexdigest().upper(), "name":"新手机"}
        assert call("/recovery-code", {"code":previous})[0] == 401
        assert call("/recovery-code", {"code":previous}, token)[0] == 200
        assert call("/recovery-code", {"code":active}, token)[0] == 200
        assert call("/recover", dict(claim, code=previous))[0] == 404
        _, sibling_invite = call("/invites", {}, token)
        _, sibling = call("/join", sibling_invite)
        _, pending = call("/invites", {}, sibling["token"])
        _, separate = call("/spaces", {"name":"独立设备"})
        proc.terminate()
        proc.wait()
        proc = start()
        assert call("/recover", claim)[0] == 200
        assert call("/recover", claim)[0] == 404
        assert call("/state", token=new_device)[1] == snapshot
        assert call("/state", token=token)[0] == call("/state", token=sibling["token"])[0] == 401
        assert call("/join", pending)[0] == 404
        assert call("/state", token=separate["token"])[0] == 200
        assert len(call("/devices", token=new_device)[1]) == 1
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
