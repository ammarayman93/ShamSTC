"""محوّلٌ صغيرٌ بين المنصّة وEvolution API.

المنصّة تعرف مزوّدَ HTTP عاماً واحداً: تبعثُ {to, text} وتنتظر ردّاً. هذا الملفُّ
يجعلُ ذلك الردَّ صادقاً: يضعُ الرسالةَ في طابور، ويفصلُ بينها وبين سابقتها فاصلاً
عشوائياً، ثم يدفعُها إلى Evolution API التي تحملُ جلسةَ واتساب الحقيقية.

الفواصلُ ليست ترفاً: واتساب يحظرُ الرقمَ الذي يبثّ عشراتِ الرسائل في دقيقة. الإيقاعُ
هنا هو صمّامُ الأمان الوحيد بين المنصّة والشريحة.

البابُ الثاني /notify هو الطريقُ الذي يصلُ فيه خبرُ العطلِ إلى المشغّل نفسه — لا إلى
مشترك. له سقفٌ وعدٌّ مستقلّان عن رسائل المشتركين، لأنَّ يومَاً بلغَ فيهِ سقفُ
الرسائلِ (200) لا يجوزُ أن يبتلعَ تحذيرَ «النسخُ توقّفَ منذُ يومين».
"""
import hmac
import ipaddress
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
# انتظارُ إعادةِ المحاولةِ بعدَ فشلِ التسليمِ (ثوانٍ × رقمِ المحاولة): مخرجٌ للقياسِ
# حتى لا تُختبَرُ دورةُ الفشلِ في نصفِ دقيقةٍ من النومِ الحقيقيِّ.
RETRY_BACKOFF = float(os.environ.get("WA_RETRY_BACKOFF", "15"))
QUEUE_MAX = 2000
PORT = int(os.environ.get("PORT", "8099"))

MAX_TEXT = 4000

# ===== بابُ الإنذارِ Operational (/notify) =====
# رقمُ المشغّل يُقرَأُ بعدَ _digits بأسفل: لا يُطبعُ في أيِّ ردٍّ ولا في السجلِّ،
# ومن لا يُضبطْهُ يبقى البابُ موصداً (503) — لأنَّ إنذاراً يذهبُ إلى رقمٍ خطأٍ
# تسرّبُ حالةَ نظامٍ كاملةٌ لغيرِه.
NOTIFY_DAILY_MAX = int(os.environ.get("WA_NOTIFY_DAILY_MAX", "40"))
NOTIFY_DEDUPE_SECONDS = float(os.environ.get("WA_NOTIFY_DEDUPE_SECONDS", "3600"))
# فجوةٌ دُنيا لكلِّ مستوى: الحرجُّ لا ينتظرُ لأنَّ انقطاعَ الراديوس لا يُنتظرُ ساعة،
# والتحذيرُ كلَّ عشرِ دقائق، والمعلومةُ كلَّ ساعة — صمَّامٌ ضدَّ cronٍ يعدو كلَّ خمسِ دقائق.
NOTIFY_GAPS = {
    "critical": float(os.environ.get("WA_NOTIFY_GAP_CRITICAL", "0")),
    "warning": float(os.environ.get("WA_NOTIFY_GAP_WARNING", "600")),
    "info": float(os.environ.get("WA_NOTIFY_GAP_INFO", "3600")),
}
NOTIFY_LABELS = {"critical": "حرج", "warning": "تحذير", "info": "معلومة"}


def _parse_nets(raw, fallback="127.0.0.0/8,::1"):
    """قوائمُ الشبكاتِ تُقرَأُ مرَّةً عندَ الإقلاع: CIDRٌ معطوبٌ لا يُفتحُ به البابُ كلُّه."""
    def build(text):
        nets = []
        for chunk in (text or "").split(","):
            chunk = chunk.strip()
            if not chunk:
                continue
            try:
                nets.append(ipaddress.ip_network(chunk, strict=False))
            except ValueError:
                return None
        return nets or None

    nets = build(raw)
    if nets is None:
        if raw and raw.strip() != fallback.strip():
            print(f"تحذير: WA_NOTIFY_NETS غيرُ صالحٍ ({raw}) — استُخدمَ الافتراضيُّ {fallback}.", flush=True)
        nets = build(fallback)
    return nets


# الطرفُ المسموحُ لهُ بالإنذارِ: loopback المضيفِ وحدَهُ افتراضياً. لا تُقرأُ ترويسةٌ
# هنا (X-Forwarded-For) لأنَّ الجسرَ لا يقفُ خلفَ وكيلٍ — عنوانُ الاتصالِ هو الحقيقةُ،
# وهو نفسُ الدرسِ الذي أُغلقَ بهِ بابُ /health/backup في المنصّة (#250).
NOTIFY_NETS = _parse_nets(os.environ.get("WA_NOTIFY_NETS", "127.0.0.0/8,::1"))

_queue = deque()
_cv = threading.Condition()
_last_sent = 0.0
_day = ""
_sent_today = 0
_notify_today = 0
_notify_last = {}
_notify_seen = {}
_stats = {"sent": 0, "failed": 0, "last_error": "", "notified": 0, "notify_suppressed": 0,
          "oversize_refused": 0}


def _digits(raw):
    return "".join(ch for ch in str(raw or "") if ch.isdigit())


# أرقامُ الهاتفِ تُكتبُ بأيادٍ بشريةٍ على السيرفر: +963 944 xxx xxx، والأرقامُ التي
# يفهمُها واتسابُ أرقامٌ مجرّدةٌ، فلا يُمرَّرُ الرقمُ إلى الإرسالِ كما كُتبَ في .env.
ADMIN_NUMBER = _digits(os.environ.get("WA_ADMIN_NUMBER", ""))


def _roll_day():
    """عدّادٌ يوميٌّ يُصفَّرُ عند منتصف الليل المحلي — سقفُ حظرٍ لا سقفُ عدالة.

    يُغلَفُ بالقفلِ نفسِهِ لأنَّ ما يمسحُهُ حالةٌ مشتركةٌ بين خيطِ الإرسالِ وخيوطِ
    HTTP؛ والقفلُ قابلٌ لإعادةِ الدخولِ فيُنادى من داخلِ `with _cv:` بلا طُرُقٍ.
    """
    global _day, _sent_today, _notify_today
    with _cv:
        today = time.strftime("%Y-%m-%d")
        if today != _day:
            _day = today
            _sent_today = 0
            _notify_today = 0
            _notify_last.clear()
            _notify_seen.clear()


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


def _customer_cap_hit(job, sent_today):
    """سقفُ رسائلِ المشتركين لا يمسُّ إنذارَ المشغّلِ: صمتُ بابِهِ أسوأُ من تأخيرِ رسالةٍ."""
    return job.get("kind") != "notify" and DAILY_MAX > 0 and sent_today >= DAILY_MAX


def _worker():
    global _last_sent, _sent_today, _notify_today
    while True:
        with _cv:
            while not _queue:
                _cv.wait()
            job = _queue.popleft()

        _roll_day()
        is_alert = job.get("kind") == "notify"
        # السقفُ اليوميُّ يحمي الشريحةَ من بثِّ رسائلِ المشتركين، لا من إعلامِ المشغّلِ
        # بأنَّ النسخَ توقّفَ منذُ يومين: إن شاركتهُ صمتَ الإنذارُ كلُّه.
        if _customer_cap_hit(job, _sent_today):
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
                    time.sleep(RETRY_BACKOFF * attempt)
        _last_sent = time.time()

        with _cv:
            if ok:
                _stats["sent"] += 1
                if is_alert:
                    _stats["notified"] += 1
                else:
                    _sent_today += 1
            else:
                _stats["failed"] += 1
                _stats["last_error"] = error
                if is_alert:
                    # إنذارٌ فشلَ لا يُترَكُ مقفلاً بسببِهِ: تُمحى بصمتُهُ ويُردُّ مكانُهُ
                    # من السقفِ، ليَجولَ الفحصُ القادمُ بهِ من جديدٍ بدلَ أن يسكتَ العطلُ.
                    _notify_seen.pop(job.get("dedupe", ""), None)
                    _notify_today = max(0, _notify_today - 1)
                    # فجوةُ المستوى تُرَدُّ معَها: الحجزُ صُنعَ لرسالةٍ ستخرجُ، فإذا لم
                    # تخرجْ تركتْ ستراً على كلِّ إنذارٍ آخرَ من المستوى نفسِهِ عشرَ دقائق.
                    severity = job.get("severity", "")
                    previous = job.get("prev_last")
                    if previous is None:
                        _notify_last.pop(severity, None)
                    else:
                        _notify_last[severity] = previous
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


def _peer_allowed(peer):
    """الحكمُ على عنوانِ الاتصالِ لا على ترويسةٍ: الجسرُ لا يقفُ خلفَ وكيلٍ، فالنصُّ
    الذي يرسلُهُ العميلُ في X-Forwarded-For لا يغيّرُ مَن وصلَ فعلاً."""
    try:
        ip = ipaddress.ip_address(peer)
    except ValueError:
        return False
    return any(ip in net for net in NOTIFY_NETS)


def _notify_block_reason(severity, digest):
    """سببُ المنعِ بالعربيةِ حين لا يجوزُ تمريرُ الإنذارِ، وإلا ''.

    تُنادى داخلَ قفلِ الطابورِ لأنَّ ما تقرأُهُ (آخرُ وقتٍ لكلِّ مستوى، عدّادُ اليومِ،
    بصماتُ النصوصِ) حالةٌ مشتركةٌ بين خيوطِ HTTP: فحصٌ بلا قفلٍ يعني عِدَّةَ نِدائِدَ
    في اللحظةِ نفسِها تعبرُ جميعاً ثم تُدفَعُ جميعاً — وهو عينُ ما تُمنعُ منهُ البابَ.
    """
    now = time.time()
    if NOTIFY_DAILY_MAX > 0 and _notify_today >= NOTIFY_DAILY_MAX:
        return f"بلغَ سقفُ الإنذاراتِ اليوميَّ ({NOTIFY_DAILY_MAX}) — انتظارُ الغدِ أو رفعُ السقفِ قرارُ مشغّلٍ لا عطل."
    gap = NOTIFY_GAPS.get(severity, NOTIFY_GAPS["warning"])
    last = _notify_last.get(severity)
    if gap > 0 and last is not None and (now - last) < gap:
        return (f"مضى على آخرِ إنذارٍ من مستوى «{NOTIFY_LABELS.get(severity, severity)}» "
                f"{int(now - last)} ثانيةً، والفجوةُ {int(gap)} — يُتجاهَلُ التكرارُ لا العطلُ.")
    seen = _notify_seen.get(digest)
    if seen is not None and (now - seen) < NOTIFY_DEDUPE_SECONDS:
        return "هذا النصُّ بعينِهِ بلغَ المشغَّلَ في هذه النافذة — لا يُعاد."
    return ""


class Handler(BaseHTTPRequestHandler):
    server_version = "ShamSTC-WA-Bridge/1.0"

    # الحدُّ الأعلى لجسمِ الطلبِ: الجسرُ يحبسُهُ في حاويةٍ بـ96 ميغابايتٍ، فسطرٌ واحدٌ
    # بـ«Content-Length: 2G» عندَ قراءةٍ عمياءَ يقتلُ الحاويةَ قبلَ أن يُقرأَ الردُّ.
    REQ_BODY_MAX = 65536
    # ما يُتلَى ويُرمى حفاظاً على وصولِ الجوابِ — دفتراً بدفتيرٍ، فلا يُخزَّنُ كلُّهُ.
    DISCARD_MAX = 8 << 20

    def log_message(self, fmt, *args):
        # السجلُّ الافتراضي يكتبُ كلَّ نداءٍ صفّاً؛ نكتفي بما يفيد.
        pass

    def _declared_length(self):
        """كمُّ ما أعلنَ الطلبُ أنَّهُ يرسلُ، أو صفرٌ إن لم يُعلَنْ شيءٌ صالحٌ."""
        try:
            length = int(self.headers.get("Content-Length") or 0)
        except (TypeError, ValueError):
            return 0
        return length if length > 0 else 0

    def _drain(self):
        """الجسمُ الذي تُرِكَ في الشبكةِ يجعلُ ويندوزُ يبعثُ RSTاً مكانَ الردِّ، فلا يرى
        المرسِلُ 401 بل «انقطعتِ الصلةُ» — والرفضُ بلا سببٍ مقروءٍ أسوأُ من الرفضِ.
        لذلكَ يُصرَفُ الجسمُ قبلَ كلِّ جوابٍ لم يقرَأْهُ صاحبُهُ، دفتراً بدفتيرٍ،
        ولا يُتلَى ما فوقَ سقفٍ معلومٍ تُلغَى عندهُ الصلةُ بدلَ أن تُبتلعَ الذاكرةُ."""
        length = self._declared_length()
        if not length or length > self.DISCARD_MAX:
            return
        remaining = length
        try:
            while remaining > 0:
                chunk = self.rfile.read(min(remaining, 65536))
                if not chunk:
                    return
                remaining -= len(chunk)
        except Exception:
            pass

    def _json(self, code, payload):
        if not getattr(self, "_body_read", False):
            self._drain()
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
            alerts = _notify_today
        payload = {
            "ok": True,
            "instance": INSTANCE,
            "state": _connection_state(),
            "queued": queued,
            "sent_today": _sent_today,
            "daily_max": DAILY_MAX,
            "min_interval": MIN_INTERVAL,
            "jitter": JITTER,
            # رقمُ المشغّلِ لا يظهرُ هنا ولا في أيِّ ردٍّ: الحالةُ تُخبَرُ لا تُرسَل.
            "admin_number_set": bool(ADMIN_NUMBER),
            "alerts_today": alerts,
            "alerts_daily_max": NOTIFY_DAILY_MAX,
        }
        payload.update(stats)
        self._json(200, payload)

    def _read_json(self):
        """جسمُ الطلبِ شيءٌ مقروءٌ أو ردٌّ بالعربية. ما قُرِئَ يُعلَّمُ مقروءً فلا يُذفَلُ
        في _json، وما تجاوزَ السقفَ يُصرَفُ هناك دفتراً دفتراً ولا يُحمَلُ إلى الذاكرةِ."""
        length = self._declared_length()
        if length > self.REQ_BODY_MAX:
            self._json(413, {"ok": False, "error": f"الجسمُ أكبرُ من {self.REQ_BODY_MAX} بايت"})
            return None
        self._body_read = True
        try:
            body = json.loads(self.rfile.read(length).decode("utf-8"))
        except Exception:
            self._json(400, {"ok": False, "error": "الجسم ليس JSON صالحاً"})
            return None
        if not isinstance(body, dict):
            # قائمةٌ أو رقمٌ مكانَ الشيءِ: لا يُلمَسُ بـ.get، والردُّ أحسنُ من انقطاعٍ.
            self._json(400, {"ok": False, "error": "الجسمُ يجبُ أن يكونَ شيئاً لا قائمة"})
            return None
        return body

    def _authorized(self):
        """بوّابتا الكتابةِ مشروطتانِ بالمفتاحِ نفسِهِ: لا بابَ ثانٍ بلا حارسٍ ثانٍ."""
        if not TOKEN:
            self._json(503, {"ok": False, "error": "BRIDGE_TOKEN غير مضبوط على الجسر"})
            return False
        header = self.headers.get("Authorization", "")
        given = header[7:].strip() if header.lower().startswith("bearer ") else ""
        if not hmac.compare_digest(given.encode("utf-8"), TOKEN.encode("utf-8")):
            self._json(401, {"ok": False, "error": "مفتاحُ الجسر غير صحيح"})
            return False
        return True

    def _notify(self):
        """بابُ المشغّلِ وحدَهُ: نصٌّ قصيرٌ بمستوىً واحدٍ يصلُ إلى رقمٍ واحدٍ لا غير."""
        global _notify_today
        peer = self.client_address[0]
        if not _peer_allowed(peer):
            # 403 لا 404: الطرفُ الذي وصلَ فعلاً له حقُّ أن يعرفَ أنَّ البابَ موجودٌ
            # وأنَّهُ مُغلَقٌ عليهِ، ومن لا يعرفُ العنوانَ أصلاً لا يُجابُ من هنا.
            self._json(403, {"ok": False, "error": "المصدرُ غيرُ مسموحٍ له بالإنذارِ"})
            return
        if not API_KEY:
            self._json(503, {"ok": False, "error": "WHATSAPP_API_KEY غير مضبوط على الجسر"})
            return
        if not ADMIN_NUMBER:
            self._json(503, {"ok": False, "error": "WA_ADMIN_NUMBER غير مضبوط — لا رقمَ للمشغّلِ يُنبَّهُ"})
            return

        body = self._read_json()
        if body is None:
            return
        severity = str(body.get("severity") or "warning").strip().lower()
        if severity not in NOTIFY_LABELS:
            self._json(400, {"ok": False, "error": "المستوى أحدُ ثلاثةٍ: critical أو warning أو info"})
            return
        text = str(body.get("text") or body.get("message") or "").strip()
        if not text:
            self._json(400, {"ok": False, "error": "النصّ فارغ"})
            return
        alert = f"[إنذارُ {NOTIFY_LABELS[severity]}] {text}"
        if len(alert) > MAX_TEXT:
            # الرفضُ عندَ البابِ إلقاءٌ لا تأجيلٌ: بلا عدٍّ لا يعلمُ المشغّلُ أنَّ
            # إنذاراً كُتِبَ ولم يصلْ. المكانُ اليوميُّ لم يُحفَظْ بعدُ، فلا يُحرَقُ هنا.
            with _cv:
                _stats["oversize_refused"] += 1
            self._json(400, {"ok": False, "error": "النصّ أطول من الحدّ"})
            return

        digest = f"{severity}|{text}"
        _roll_day()
        with _cv:
            reason = _notify_block_reason(severity, digest)
            if reason:
                _stats["notify_suppressed"] += 1
                self._json(429, {"ok": False, "status": "suppressed", "error": reason})
                return
            previous_last = _notify_last.get(severity)
            _notify_last[severity] = time.time()
            _notify_seen[digest] = time.time()
            # المكانُ يُحجزُ عندَ البابِ لا عندَ التسليمِ: وإلا مرَّت عشرةُ طلباتٍ
            # في ثانيةٍ واحدةٍ فوقَ السقفِ لأنَّ العاملَ لم يفرغْ بعدُ للأولِ.
            # إن فشلَ الإرسالُ رُدَّ الحجزُ في _worker.
            _notify_today += 1
            job = {"to": ADMIN_NUMBER, "text": alert, "status": "pending", "error": "",
                   "kind": "notify", "dedupe": digest, "severity": severity,
                   "prev_last": previous_last, "event": threading.Event()}
            # الإنذارُ يسبقُ الطابورَ لا يصطفُ في آخرِهِ: انتظارُ رسالةِ ترحيبٍ خلفَ
            # مئتي رسالةٍ يعني أنَّ العطلَ يُعلَنُ بعدَ مئتي فاصلٍ عشوائيٍّ.
            _queue.appendleft(job)
            position = len(_queue)
            _cv.notify()

        self._json(200, {"ok": True, "status": "queued", "severity": severity,
                         "position": position})

    def do_POST(self):
        path = self.path.split("?")[0]
        if path not in ("/send", "/notify"):
            self._json(404, {"ok": False, "error": "المسار غير موجود"})
            return
        if not self._authorized():
            return
        if path == "/notify":
            self._notify()
            return
        if not API_KEY:
            self._json(503, {"ok": False, "error": "WHATSAPP_API_KEY غير مضبوط على الجسر"})
            return

        body = self._read_json()
        if body is None:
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
            with _cv:
                _stats["oversize_refused"] += 1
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
    if not ADMIN_NUMBER:
        print("تحذير: WA_ADMIN_NUMBER فارغ — /notify سيردّ 503 فلا إنذاراتِ تشغيلٍ قبلَ ضبطِهِ.", flush=True)
    threading.Thread(target=_worker, name="wa-worker", daemon=True).start()
    server = ThreadingHTTPServer(("0.0.0.0", PORT), Handler)
    print(f"جسرُ واتساب يسمعُ على {PORT} وينادي {EVOLUTION_URL} (الجلسة {INSTANCE})", flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
