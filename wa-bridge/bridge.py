"""محوّلٌ صغيرٌ بين المنصّة وEvolution API.

المنصّة تعرف مزوّدَ HTTP عاماً واحداً: تبعثُ {to, text} وتنتظر ردّاً. هذا الملفُّ
يجعلُ ذلك الردَّ صادقاً: يضعُ الرسالةَ في طابور، ويفصلُ بينها وبين سابقتها فاصلاً
عشوائياً، ثم يدفعُها إلى Evolution API التي تحملُ جلسةَ واتساب الحقيقية.

الفواصلُ ليست ترفاً: واتساب يحظرُ الرقمَ الذي يبثّ عشراتِ الرسائل في دقيقة. الإيقاعُ
هنا هو صمّامُ الأمان الوحيد بين المنصّة والشريحة.
"""
import hmac
import json
import os
import random
import threading
import time
import urllib.error
import urllib.request
from collections import deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

EVOLUTION_URL = os.environ.get("EVOLUTION_URL", "http://evolution:8080").rstrip("/")
API_KEY = os.environ.get("WHATSAPP_API_KEY", "").strip()
INSTANCE = os.environ.get("WHATSAPP_INSTANCE", "shamstc").strip()
TOKEN = os.environ.get("BRIDGE_TOKEN", "").strip()

MIN_INTERVAL = float(os.environ.get("WA_MIN_INTERVAL", "20"))
JITTER = float(os.environ.get("WA_JITTER", "10"))
DAILY_MAX = int(os.environ.get("WA_DAILY_MAX", "200"))
SYNC_WAIT = float(os.environ.get("WA_SYNC_WAIT", "9"))
QUEUE_MAX = 2000
PORT = int(os.environ.get("PORT", "8099"))

MAX_TEXT = 4000

_queue = deque()
_cv = threading.Condition()
_last_sent = 0.0
_day = ""
_sent_today = 0
_stats = {"sent": 0, "failed": 0, "last_error": ""}


def _digits(raw):
    return "".join(ch for ch in str(raw or "") if ch.isdigit())


def _roll_day():
    """عدّادٌ يوميٌّ يُصفَّرُ عند منتصف الليل المحلي — سقفُ حظرٍ لا سقفُ عدالة."""
    global _day, _sent_today
    today = time.strftime("%Y-%m-%d")
    if today != _day:
        _day = today
        _sent_today = 0


def _send_now(to, text):
    """نداءٌ واحدٌ إلى Evolution. يرفعُ الاستثناءَ بالعربية كي يُقرأ في السجل."""
    payload = json.dumps({"number": to, "text": text}, ensure_ascii=False).encode("utf-8")
    request = urllib.request.Request(
        f"{EVOLUTION_URL}/message/sendText/{INSTANCE}",
        data=payload,
        method="POST",
        headers={"Content-Type": "application/json", "apikey": API_KEY},
    )
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return response.status
    except urllib.error.HTTPError as ex:
        detail = ""
        try:
            detail = ex.read(300).decode("utf-8", "replace").replace("\n", " ")
        except Exception:
            pass
        raise RuntimeError(f"رفضَ الجسر (HTTP {ex.code}): {detail}".strip())
    except urllib.error.URLError as ex:
        raise RuntimeError(f"تعذّرَ الوصول إلى Evolution: {ex.reason}")


def _worker():
    global _last_sent, _sent_today
    while True:
        with _cv:
            while not _queue:
                _cv.wait()
            job = _queue.popleft()

        _roll_day()
        if DAILY_MAX > 0 and _sent_today >= DAILY_MAX:
            job["status"] = "failed"
            job["error"] = f"بلغَ السقفُ اليوميَّ ({DAILY_MAX}) — تُؤجَّلُ الرسائلُ إلى الغد."
            _finish(job)
            continue

        # الفاصلُ يُحسَبُ من آخر رسالةٍ خرجت فعلاً، لا من وقت الدخول إلى الطابور.
        while True:
            wait = (_last_sent + MIN_INTERVAL + random.uniform(0, JITTER)) - time.time()
            if wait <= 0:
                break
            time.sleep(min(wait, 5))

        ok = False
        error = ""
        last_exc = None
        for attempt in (1, 2, 3):
            try:
                _send_now(job["to"], job["text"])
                ok = True
                break
            except Exception as ex:
                last_exc = ex
                error = str(ex)
                if attempt < 3:
                    time.sleep(15 * attempt)
        _last_sent = time.time()

        with _cv:
            if ok:
                _sent_today += 1
                _stats["sent"] += 1
            else:
                _stats["failed"] += 1
                _stats["last_error"] = error
        job["status"] = "sent" if ok else "failed"
        job["error"] = "" if ok else (error or str(last_exc or ""))
        _finish(job)


def _finish(job):
    event = job.get("event")
    if event is not None:
        event.set()


def _connection_state():
    """حالةُ الجلسة كما تراها Evolution — لا تُخمَّن من نجاح رسالةٍ واحدة."""
    try:
        request = urllib.request.Request(
            f"{EVOLUTION_URL}/instance/connectionState/{INSTANCE}",
            headers={"apikey": API_KEY},
        )
        with urllib.request.urlopen(request, timeout=8) as response:
            data = json.loads(response.read(4000).decode("utf-8", "replace"))
        state = (data.get("instance") or {}).get("state") or data.get("state")
        return state or "unknown"
    except Exception as ex:
        return f"unreachable: {ex}"


class Handler(BaseHTTPRequestHandler):
    server_version = "ShamSTC-WA-Bridge/1.0"

    def log_message(self, fmt, *args):
        # السجلُّ الافتراضي يكتبُ كلَّ نداءٍ صفّاً؛ نكتفي بما يفيد.
        pass

    def _json(self, code, payload):
        raw = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def do_GET(self):
        if self.path.split("?")[0] not in ("/health", "/status"):
            self._json(404, {"ok": False, "error": "المسار غير موجود"})
            return
        _roll_day()
        with _cv:
            queued = len(_queue)
            stats = dict(_stats)
        payload = {
            "ok": True,
            "instance": INSTANCE,
            "state": _connection_state(),
            "queued": queued,
            "sent_today": _sent_today,
            "daily_max": DAILY_MAX,
            "min_interval": MIN_INTERVAL,
            "jitter": JITTER,
        }
        payload.update(stats)
        self._json(200, payload)

    def do_POST(self):
        if self.path.split("?")[0] != "/send":
            self._json(404, {"ok": False, "error": "المسار غير موجود"})
            return
        if not TOKEN:
            self._json(503, {"ok": False, "error": "BRIDGE_TOKEN غير مضبوط على الجسر"})
            return
        header = self.headers.get("Authorization", "")
        given = header[7:].strip() if header.lower().startswith("bearer ") else ""
        if not hmac.compare_digest(given.encode("utf-8"), TOKEN.encode("utf-8")):
            self._json(401, {"ok": False, "error": "مفتاحُ الجسر غير صحيح"})
            return
        if not API_KEY:
            self._json(503, {"ok": False, "error": "WHATSAPP_API_KEY غير مضبوط على الجسر"})
            return

        try:
            length = int(self.headers.get("Content-Length") or 0)
            body = json.loads(self.rfile.read(length).decode("utf-8"))
        except Exception:
            self._json(400, {"ok": False, "error": "الجسم ليس JSON صالحاً"})
            return

        to = _digits(body.get("to"))
        text = str(body.get("text") or "").strip()
        if len(to) < 10 or len(to) > 15:
            self._json(400, {"ok": False, "error": "رقمٌ غير صالح للإرسال"})
            return
        if not text:
            self._json(400, {"ok": False, "error": "النصّ فارغ"})
            return
        if len(text) > MAX_TEXT:
            self._json(400, {"ok": False, "error": "النصّ أطول من الحدّ"})
            return

        _roll_day()
        with _cv:
            if len(_queue) >= QUEUE_MAX:
                self._json(429, {"ok": False, "error": "طابورُ الجسر ممتلئ — أعِدِ المحاولة لاحقاً"})
                return
            if DAILY_MAX > 0 and _sent_today + len(_queue) >= DAILY_MAX:
                self._json(429, {"ok": False, "error": f"السقفُ اليوميُّ ({DAILY_MAX}) بلغَه الطابور"})
                return
            job = {"to": to, "text": text, "status": "pending", "error": "",
                   "event": threading.Event()}
            _queue.append(job)
            position = len(_queue)
            _cv.notify()

        # منتظرٌ قصيرٌ كي يبقى سطرُ الصندوق صادقاً حين يكون الطابور فارغاً؛
        # فإن طال الانتظارُ ردَّ 202 وقال «في الطابور» بدل أن يكذب بكلمة «أُرسلت».
        if job["event"].wait(SYNC_WAIT):
            if job["status"] == "sent":
                self._json(200, {"ok": True, "status": "sent", "to": to})
            else:
                self._json(502, {"ok": False, "status": "failed", "error": job["error"]})
            return
        self._json(202, {"ok": True, "status": "queued", "position": position, "to": to})


def main():
    if not API_KEY:
        print("تحذير: WHATSAPP_API_KEY فارغ — /send سيردّ 503 حتى يُضبط.", flush=True)
    if not TOKEN:
        print("تحذير: BRIDGE_TOKEN فارغ — /send سيردّ 503 حتى يُضبط.", flush=True)
    threading.Thread(target=_worker, name="wa-worker", daemon=True).start()
    server = ThreadingHTTPServer(("0.0.0.0", PORT), Handler)
    print(f"جسرُ واتساب يسمعُ على {PORT} وينادي {EVOLUTION_URL} (الجلسة {INSTANCE})", flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
