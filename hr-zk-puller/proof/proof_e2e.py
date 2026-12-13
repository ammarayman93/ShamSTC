#!/usr/bin/env python3
"""
إثباتٌ على نسخةِ قياس: جهازُ ZK وهميٌّ يستمعُ على TCP ويحاكي بروتوكولَ pyzk 0.9
(ربطٌ + مفتاحُ اتصالٍ + قراءةُ الأحجامِ + قراءةُ الموظفينِ والبصماتِ عبر المخزنِ)،
وخادمُ استقبالٍ وهميٌّ يحاكي بوابةَ /api/hr/ingest بفهرسِ تكرارٍ على ExternalId.
ثم يُشغَّلُ puller.py كما هو مرتين: الأولى تُحفظُ البصماتُ، والثانيةُ بمؤشّرٍ
محذوفٍ تُرفضُ كلُّها مكررةً في الخادم — وهذا ما يمنعُ التكرارَ حتى لو ضاعَ
المؤشّرُ المحلي. وتُقاسُ أيضاً حلقتانِ فاشلتان: مفتاحُ اتصالٍ خطأ، وجهازٌ متوقّفٌ،
كي يُثبَتَ أنَّ الحالةَ في الشاشةِ تُطفَأُ بسببٍ مسموعٍ لا بصمت.

يُشغَّلُ من جذرِ المستودعِ بمفسّرِ البيئة:
    python hr-zk-puller/proof/proof_e2e.py
"""

import json
import os
import socket
import struct
import subprocess
import sys
import tempfile
import threading
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

AK = 0x1234
KEY = "0123456789abcdef0123456789abcdef"
COMM_KEY = 12345
ZK_PORT = 14370
API_PORT = 5055

# مستخدمٌ واحدٌ مربوطٌ في الخادمِ ("1001") وأربعُ بصماتٍ يومَ واحد.
USERS = [{"uid": 1, "user_id": "1001", "name": "موظف"}]
PUNCHES = [
    ("1001", datetime(2026, 12, 12, 8, 0, 0), 0),
    ("1001", datetime(2026, 12, 12, 16, 0, 0), 1),
]

MACHINE_PREPARE_DATA_1 = 20560
MACHINE_PREPARE_DATA_2 = 32130
CMD_EXIT = 1001
CMD_DATA = 1501
CMD_ACK_OK = 2000
CMD_ACK_UNAUTH = 2005
CMD_CONNECT = 1000
CMD_AUTH = 1102
CMD_GET_FREE_SIZES = 50
CMD_BUFFER_READ = 1503
CMD_ATTLOG_RRQ = 13
CMD_USERTEMP_RRQ = 9


def encode_time(moment):
    value = (
        ((moment.year % 100) * 12 * 31 + (moment.month - 1) * 31 + moment.day - 1)
        * 86400
        + (moment.hour * 60 + moment.minute) * 60
        + moment.second
    )
    return struct.pack("<I", value)


def make_commkey(key, session_id, ticks=50):
    key = int(key)
    k = 0
    for i in range(32):
        k = (k << 1 | 1) if key & (1 << i) else (k << 1)
    k += session_id
    k = struct.pack("I", k)
    k = struct.unpack("BBBB", k)
    k = struct.pack(
        "BBBB",
        k[0] ^ ord("Z"), k[1] ^ ord("K"), k[2] ^ ord("S"), k[3] ^ ord("O"))
    k = struct.unpack("HH", k)
    k = struct.pack("HH", k[1], k[0])
    b = 0xFF & ticks
    k = struct.unpack("BBBB", k)
    return struct.pack(
        "BBBB", k[0] ^ b, k[1] ^ b, b, k[3] ^ b)


def read_exact(sock, count):
    chunks = b""
    while len(chunks) < count:
        piece = sock.recv(count - len(chunks))
        if not piece:
            return None
        chunks += piece
    return chunks


def reply(sock, command, session, payload=b""):
    header = struct.pack("<4H", command, 0, session, 0)
    top = struct.pack("<HHI", MACHINE_PREPARE_DATA_1, MACHINE_PREPARE_DATA_2,
                      len(header) + len(payload))
    sock.sendall(top + header + payload)


def attendance_payload():
    body = b"".join(
        struct.pack("<I4sBB2sI", int(user_id), encode_time(moment), 0, punch, b"\x00\x00", 0)
        for user_id, moment, punch in PUNCHES)
    return struct.pack("<I", len(body)) + body


def users_payload():
    body = b""
    for user in USERS:
        body += struct.pack(
            "<HB5s8sIxBhI",
            user["uid"], 0, b"0" + b"\x00" * 4,
            user["name"].encode("utf-8")[:8].ljust(8, b"\x00")[:8],
            0, 0, 0, int(user["user_id"]))
    return struct.pack("<I", len(body)) + body


def sizes_payload():
    fields = [0] * 20
    fields[4] = len(USERS)
    fields[8] = len(PUNCHES)
    return struct.pack("20i", *fields)


def handle_client(conn):
    try:
        while True:
            top = read_exact(conn, 8)
            if top is None:
                return
            magic1, magic2, length = struct.unpack("<HHI", top)
            if (magic1, magic2) != (MACHINE_PREPARE_DATA_1, MACHINE_PREPARE_DATA_2):
                return
            body = read_exact(conn, length)
            if body is None or len(body) < 8:
                return
            command, _checksum, session, _reply_id = struct.unpack("<4H", body[:8])
            payload = body[8:]

            if command == CMD_CONNECT:
                reply(conn, CMD_ACK_UNAUTH, AK)
            elif command == CMD_AUTH:
                if payload == make_commkey(COMM_KEY, AK):
                    reply(conn, CMD_ACK_OK, AK)
                else:
                    reply(conn, CMD_ACK_UNAUTH, AK)
            elif command == CMD_GET_FREE_SIZES:
                reply(conn, CMD_ACK_OK, session, sizes_payload())
            elif command == CMD_BUFFER_READ:
                which = struct.unpack("<h", payload[1:3])[0]
                if which == CMD_ATTLOG_RRQ:
                    reply(conn, CMD_DATA, session, attendance_payload())
                elif which == CMD_USERTEMP_RRQ:
                    reply(conn, CMD_DATA, session, users_payload())
                else:
                    reply(conn, CMD_ACK_OK, session)
            elif command == CMD_EXIT:
                reply(conn, CMD_ACK_OK, session)
                return
            else:
                reply(conn, CMD_ACK_OK, session)
    except OSError:
        return
    finally:
        conn.close()


class ZkServer(threading.Thread):
    def __init__(self, port):
        super().__init__(daemon=True)
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.sock.bind(("127.0.0.1", port))
        self.sock.listen(8)
        self.port = port
        self.closed = False

    def run(self):
        while not self.closed:
            try:
                conn, _ = self.sock.accept()
            except OSError:
                return
            threading.Thread(target=handle_client, args=(conn,), daemon=True).start()

    def stop(self):
        self.closed = True
        try:
            self.sock.close()
        except OSError:
            pass


STORE = {"punches": [], "statuses": [], "devices_asked": 0}
LOCK = threading.Lock()


class IngestHandler(BaseHTTPRequestHandler):
    def log_message(self, *_args):
        pass

    def _body(self):
        size = int(self.headers.get("Content-Length", "0"))
        return json.loads(self.rfile.read(size).decode("utf-8")) if size else None

    def _send(self, code, payload):
        raw = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def _authorized(self):
        if self.headers.get("X-Hr-Ingest-Key") == KEY:
            return True
        self._send(401, {"success": False, "message": "مفتاح غير صحيح", "data": None})
        return False

    def do_GET(self):
        if self.path != "/api/hr/ingest/devices" or not self._authorized():
            return
        with LOCK:
            STORE["devices_asked"] += 1
        self._send(200, {"success": True, "message": "ok", "data": {"items": [
            {"id": 1, "name": "جهازُ القياس", "ipAddress": None,
             "port": ZK_PORT, "serialNumber": "A667233160466", "pullable": True}]}})

    def do_POST(self):
        if not self._authorized():
            return
        body = self._body() or {}
        if self.path == "/api/hr/ingest/status":
            with LOCK:
                STORE["statuses"].append(body)
            self._send(200, {"success": True, "message": "ok", "data": body})
            return
        if self.path == "/api/hr/ingest/punches":
            saved = skipped = unmatched = 0
            with LOCK:
                known = {p["externalId"] for p in STORE["punches"]}
                for punch in body.get("punches", []):
                    if punch["externalId"] in known:
                        skipped += 1
                        continue
                    known.add(punch["externalId"])
                    STORE["punches"].append(punch)
                    saved += 1
                    if punch["pin"] != "1001":
                        unmatched += 1
            self._send(200, {"success": True, "message": "ok",
                             "data": {"saved": saved, "skipped": skipped,
                                      "unmatched": unmatched}})
            return
        self._send(404, {"success": False, "message": "مسار غير معروف", "data": None})


def run_puller(workdir, base_env, extra_env):
    env = dict(base_env)
    env.update(extra_env)
    result = subprocess.run(
        [sys.executable, str(Path(__file__).resolve().parent.parent / "puller.py"), "--once"],
        cwd=str(workdir), env=env, capture_output=True, text=True, timeout=120)
    return result


def main():
    workdir = Path(tempfile.mkdtemp(prefix="zk-proof-"))
    api = ThreadingHTTPServer(("127.0.0.1", API_PORT), IngestHandler)
    threading.Thread(target=api.serve_forever, daemon=True).start()
    zk = ZkServer(ZK_PORT)
    zk.start()

    base_env = dict(os.environ)
    base_env.update({
        "HR_API_BASE": f"http://127.0.0.1:{API_PORT}",
        "HR_INGEST_KEY": KEY,
        "ZK_IP": "127.0.0.1",
        "ZK_DEVICE_ID": "1",
        "ZK_TIMEOUT": "5",
        "CURSOR_FILE": str(workdir / "cursor.json"),
        "ZK_COMM_KEY": str(COMM_KEY),
    })

    failures = []

    def check(name, condition, detail=""):
        print(("PASS  " if condition else "FAIL  ") + name + (f" — {detail}" if detail and not condition else ""))
        if not condition:
            failures.append(name)

    first = run_puller(workdir, base_env, {})
    check("الدورة الأولى: المفتاحُ الصحيحُ يفتحُ الجهازَ وتُرفعُ البصمات",
          first.returncode == 0 and STORE["punches"] and
          len(STORE["punches"]) == len(PUNCHES),
          first.stdout + first.stderr)
    check("الدورة الأولى: الحالةُ تُبلَّغُ ناجحة",
          any(s.get("ok") for s in STORE["statuses"]), str(STORE["statuses"]))
    check("البصمةُ الخارجيةُ ثابتةٌ على صيغةِ zk",
          all(p["externalId"].startswith("zk:") for p in STORE["punches"]),
          str(STORE["punches"]))

    cursor = json.loads((workdir / "cursor.json").read_text(encoding="utf-8"))
    check("مؤشّرُ السحبِ حُفِظَ بعدَ الدفعةِ الناجحة",
          cursor.get("devices", {}).get("1"), json.dumps(cursor))

    (workdir / "cursor.json").unlink()
    second = run_puller(workdir, base_env, {})
    check("الدورة الثانيةُ بمؤشّرٍ محذوف: الخادمُ يردُّ كلَّها مكررةً",
          second.returncode == 0 and len(STORE["punches"]) == len(PUNCHES)
          and "0 جديدة" in second.stdout and f"{len(PUNCHES)} مكررة" in second.stdout,
          second.stdout + second.stderr)

    bad_key = run_puller(workdir, base_env, {"ZK_COMM_KEY": "99999"})
    last = STORE["statuses"][-1] if STORE["statuses"] else {}
    check("مفتاحُ اتصالٍ خطأ: حلقةٌ فاشلةٌ بسببٍ مسمّى (Comm Key)",
          bad_key.returncode == 0 and last.get("ok") is False
          and "Comm Key" in (last.get("message") or ""),
          bad_key.stdout + bad_key.stderr + str(last))

    zk.stop()
    offline = run_puller(workdir, base_env, {})
    last = STORE["statuses"][-1] if STORE["statuses"] else {}
    check("جهازٌ متوقّف: «متصل» تُطفَأُ برسالةٍ لا بصمت",
          offline.returncode == 0 and last.get("ok") is False
          and bool(last.get("message")),
          offline.stdout + offline.stderr + str(last))

    api.shutdown()
    print()
    print(f"البصماتُ الفريدةُ في الخادم: {len(STORE['punches'])} | "
          f"بلاغاتُ الحالة: {len(STORE['statuses'])} | طلباتُ الأجهزة: {STORE['devices_asked']}")
    if failures:
        print("فشلَ الإثبات: " + "، ".join(failures))
        return 1
    print("نجحَ الإثباتُ كاملاً.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
