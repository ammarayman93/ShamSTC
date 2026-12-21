"""سلوكُ بابِ الإنذارِ /notify — يُقاسُ على الجسرِ الحقيقيِّ لا على وصفِهِ.

الخيطُ الذي يُشغَّلُ هنا هو `bridge.py` نفسُهُ الذي يركبُ الحاويةَ، مع بديلٍ لـ`_send_now`
يُسجَّلُ ما خرجَ إليه: الإثباتُ أنَّ الرقمَ المقصودَ هو رقمُ المشغّلِ وحده، وأنَّ التكرارَ
يُسقَطُ، وأنَّ سقفَ رسائلِ المشتركين لا يُسكِتُ الإنذارَ.

العاملُ الخلفيُّ لا يعملُ في كلِّ اختبارٍ: من يقيسُ الطابورَ نفسَهُ يُوقفُهُ وإلا سرقَ
خيطٌ وظيفةً من اختبارٍ بعدَهُ، فصارَ الفحصُ يجري أحياناً بحسبِ سرعةِ الآلة.

البيئةُ تُضبطُ قبلَ الاستيرادِ لأنَّ الجسرَ يقرأُ إعداداتِهِ مرةً واحدةً عندَ الإقلاع —
وهو نفسُ ما تفعلُهُ الحاويةُ عندَ التشغيل.
"""
import collections
import io
import json
import os
import re
import sys
import threading
import time
import unittest
import urllib.error
import urllib.request

os.environ.setdefault("BRIDGE_TOKEN", "test-bridge-token-32-chars-abcdef")
os.environ.setdefault("WHATSAPP_API_KEY", "test-evolution-key")
os.environ.setdefault("WA_ADMIN_NUMBER", "+963 944 000 000")
os.environ.setdefault("WA_NOTIFY_NETS", "127.0.0.0/8,::1")

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import bridge  # noqa: E402
import notify_cli  # noqa: E402

ADMIN = bridge.ADMIN_NUMBER
_OUT = []
# لا نداءَ شبكيَّ في الاختباراتِ إطلاقاً: الاستبدالُ مرَّةً واحدةً عندَ الاستيرادِ،
# لا في teardown، لأنَّ خيطاً متأخراً قد يستيقظُ بعدَ انتهاءِ الاختبارِ فيجدُ البابَ مفتوحاً.
bridge._send_now = lambda to, text: _OUT.append((to, text)) or 200


_PORT = {"next": 0}
# منفذٌ ثابتٌ من خارجِ نطاقِ ويندوزَ الديناميكيِّ (49152+): الاختبارُ يغلقُ ويفتحُ
# منافذَ في ثوانٍ، والمنفذُ الذي تختارُهُ الآلةُ لنفسِها قد يعودُ قبلَ أن تهدأَ الشبكةُ.
# سببُ الانقطاعاتِ التي سبقتْ كانَ جسماً تُرِكَ في الشبكةِ لم يُقرَأْ — لا رقمَ المنفذِ،
# والدليلُ على ذلكَ اختبارُ البابِ المرفوضِ الذي يُصرِّحُ بسببٍ لا بصلةٍ مقطوعةٍ.
_PORT_BASE = 41517


def _listen():
    for _ in range(120):
        _PORT["next"] += 1
        try:
            server = bridge.ThreadingHTTPServer(("127.0.0.1", _PORT_BASE + _PORT["next"]),
                                                bridge.Handler)
            return server, server.server_address[1]
        except OSError:
            continue
    raise RuntimeError("لا منفذَ شاغرَ لاختبارِ الجسرِ")


class NotifyTest(unittest.TestCase):
    def setUp(self):
        del _OUT[:]
        # طابورٌ وقفلٌ جديدانِ لكلِّ اختبارٍ: خيوطُ العاملةِ القديمةُ daemonٌ ولا تموتُ،
        # فبلا قفلٍ جديدٍ يبقى كلُّ منها نائماً على قفلِهِ ولا يسرقُ عملَ الاختبارِ بعدَهُ.
        bridge._queue = collections.deque()
        bridge._cv = threading.Condition()
        bridge._notify_last.clear()
        bridge._notify_seen.clear()
        bridge._day = ""
        bridge._last_sent = 0.0
        bridge._sent_today = 0
        bridge._notify_today = 0
        bridge.MIN_INTERVAL = 0.0
        bridge.JITTER = 0.0
        bridge.DAILY_MAX = 200
        bridge.NOTIFY_DAILY_MAX = 40
        # لا نومَ في مسارِ الفشلِ: ثلاثُ محاولاتٍ بخمسَ عشرةَ ثانيةً تصنعُ اختباراً
        # بطيئاً بلا معنى، والمتغيّرُ نفسُهُ يُبطِلُ التأخُّرَ في الإنتاجِ.
        bridge.RETRY_BACKOFF = 0.0
        bridge.NOTIFY_GAPS = {"critical": 0.0, "warning": 600.0, "info": 3600.0}
        self.server, self.port = _listen()
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()
        # يُفرَّغُ الطابورُ ثم تُمنحُ ثانيةٌ قصيرةٌ لكلِّ عاملةٍ أن تَركَنَ إلى قفلِها:
        # من لا يركَن هنا يستيقظُ في الاختبارِ التالي على طابورِهِ هو.
        with bridge._cv:
            bridge._queue.clear()
        time.sleep(0.12)

    def start_worker(self):
        worker = threading.Thread(target=bridge._worker, daemon=True)
        worker.start()
        return worker

    def post(self, path, payload, token="test-bridge-token-32-chars-abcdef"):
        return self.post_raw(path, json.dumps(payload, ensure_ascii=False).encode("utf-8"), token)

    def post_raw(self, path, raw, token="test-bridge-token-32-chars-abcdef"):
        request = urllib.request.Request(
            f"http://127.0.0.1:{self.port}{path}", data=raw, method="POST",
            headers={"Content-Type": "application/json", "Authorization": "Bearer " + token})
        try:
            with urllib.request.urlopen(request, timeout=5) as response:
                return response.status, json.loads(response.read().decode("utf-8"))
        except urllib.error.HTTPError as ex:
            with ex:
                return ex.code, json.loads(ex.read().decode("utf-8"))

    def drain(self, count=1, seconds=6.0):
        deadline = time.time() + seconds
        while time.time() < deadline and len(_OUT) < count:
            time.sleep(0.05)
        return len(_OUT) >= count

    def test_requires_the_bridge_token(self):
        self.start_worker()
        # المفتاحُ الخاطئ ASCIIٌ لا عربيٌّ: ترويساتُ HTTP تُفكُّ على latin-1، فصفحةُ
        # المحطةُ لا تصلُ أصلاً إلى الجسرِ — والبابُ يُقفَلُ قبلَ ذلك بالمقارنةِ.
        code, body = self.post("/notify", {"severity": "critical", "text": "توقّفَ النسخُ"},
                               token="wrong-key-0123456789")
        self.assertEqual(code, 401, body)
        self.assertEqual(_OUT, [])

    def test_a_rejected_request_still_delivers_its_reason(self):
        """الرفضُ جوابٌ لا انقطاعٌ: جسمٌ لم يُقرَأْ بعدُ يجعلُ ويندوزَ يبعثُ RSTاً بدل 401."""
        self.start_worker()
        code, body = self.post_raw("/notify", b'{"severity":"critical","text":"' + b"x" * 400 + b'"',
                                   token="wrong-key-0123456789")
        self.assertEqual(code, 401, body)
        self.assertIn("مفتاح", body["error"])

    def test_a_body_beyond_the_cap_is_refused_before_it_is_read(self):
        """الحاويةُ 96 ميغابايتٍ: جسمٌ ضخمٌ يُردُّ بالسقفِ لا يُستنزفُ في الذاكرةِ."""
        code, body = self.post_raw("/notify", b"[" + b"1," * 70000 + b"]")
        self.assertEqual(code, 413, body)

    def test_a_json_list_is_not_a_request(self):
        code, body = self.post_raw("/notify", b'[{"severity": "critical"}]')
        self.assertEqual(code, 400, body)

    def test_alert_reaches_the_admin_number_with_a_severity_label(self):
        self.start_worker()
        code, body = self.post("/notify", {"severity": "warning", "text": "القرصُ عند 90%"})
        self.assertEqual(code, 200, body)
        self.assertTrue(self.drain(1), f"لم يخرجِ الإنذارُ: {_OUT}")
        to, text = _OUT[0]
        self.assertEqual(to, ADMIN)
        self.assertEqual(text, "[إنذارُ تحذير] القرصُ عند 90%")

    def test_body_cannot_redirect_the_alert_to_another_number(self):
        self.start_worker()
        code, body = self.post("/notify", {
            "severity": "critical", "text": "انقطعَ الراديوسُ", "to": "99999999999"})
        self.assertEqual(code, 200, body)
        self.assertTrue(self.drain(1), f"لم يخرجِ الإنذارُ: {_OUT}")
        self.assertEqual([to for to, _ in _OUT], [ADMIN])

    def test_identical_warning_is_suppressed_inside_the_window(self):
        first, _ = self.post("/notify", {"severity": "warning", "text": "شهادةٌ تنتهي"})
        second, body = self.post("/notify", {"severity": "warning", "text": "شهادةٌ تنتهي"})
        self.assertEqual(first, 200)
        self.assertEqual(second, 429, body)
        self.assertEqual(body["status"], "suppressed")

    def test_critical_is_not_held_by_the_warning_gap(self):
        self.post("/notify", {"severity": "warning", "text": "بطيءٌ في الردِّ"})
        code, body = self.post("/notify", {"severity": "critical", "text": "القاعدةُ ساقطةٌ"})
        self.assertEqual(code, 200, body)

    def test_daily_alert_cap_blocks_the_door(self):
        bridge.NOTIFY_DAILY_MAX = 1
        first, _ = self.post("/notify", {"severity": "critical", "text": "أولٌ"})
        second, body = self.post("/notify", {"severity": "critical", "text": "ثانٍ"})
        self.assertEqual(first, 200)
        self.assertEqual(second, 429, body)
        self.assertIn("سقفُ الإنذاراتِ", body["error"])

    def test_customer_daily_cap_does_not_silence_the_alert(self):
        bridge.DAILY_MAX = 5
        bridge._sent_today = 5
        self.assertTrue(bridge._customer_cap_hit({"kind": "send"}, 5),
                        "سقفُ رسائلِ المشتركين يجبُ أن يمسَّ رسائلَهُم")
        self.assertFalse(bridge._customer_cap_hit({"kind": "notify"}, 5),
                         "سقفُ المشتركين أسكتَ إنذارَ المشغّلِ")
        self.start_worker()
        code, body = self.post("/notify", {"severity": "critical", "text": "النسخُ ميتٌ"})
        self.assertEqual(code, 200, body)
        self.assertTrue(self.drain(1), f"الإنذارُ محبوسٌ خلفَ السقفِ: {_OUT}")

    def test_a_failed_delivery_refunds_its_slot(self):
        """إنذارٌ لم يخرجْ لا يُحسبُ إنذاراً وصلَ: السقفُ والفجوةُ والبصمةُ تُرَدُّ جميعاً."""
        def failing(to, text):
            raise RuntimeError("Evolution لا تجيب")

        real_send = bridge._send_now
        bridge._send_now = failing
        bridge.NOTIFY_DAILY_MAX = 1
        try:
            self.start_worker()
            code, _ = self.post("/notify", {"severity": "warning", "text": "القرصُ ممتلئٌ"})
            self.assertEqual(code, 200)
            deadline = time.time() + 8.0
            while time.time() < deadline and bridge._stats.get("failed", 0) == 0:
                time.sleep(0.05)
            self.assertGreater(bridge._stats["failed"], 0, "لم تُسجَّلْ محاولةٌ فاشلةٌ")
            self.assertEqual(bridge._notify_today, 0, "بقيَ مكانُ الإنذارِ الفاشلِ محجوزاً")

            # البابُ مفتوحٌ من جديدٍ لنصٍّ آخرَ من المستوى نفسِهِ: فجوتُ العشرِ دقائق
            # صُنِعَتْ لرسالةٍ خرجتْ، لا لمحاولةٍ سقطتْ في الطريقِ.
            bridge._send_now = real_send
            code, body = self.post("/notify", {"severity": "warning", "text": "الشهادةُ تنتهي"})
            self.assertEqual(code, 200, body)
            self.assertTrue(self.drain(1), f"لم يخرجِ الإنذارُ بعدَ الفشلِ: {_OUT}")
        finally:
            bridge._send_now = real_send

    def test_a_delivered_warning_holds_its_level_gap(self):
        """الردُّ على الفشلِ لا يفتحُ البابَ للتكرارِ الناجحِ: وصلَ → صمتٌ حتى الفجوةِ."""
        self.start_worker()
        first, _ = self.post("/notify", {"severity": "warning", "text": "بطيءٌ"})
        self.assertTrue(self.drain(1), f"لم يخرجِ الإنذارُ الأولُ: {_OUT}")
        self.assertEqual(first, 200)
        code, body = self.post("/notify", {"severity": "warning", "text": "بطيءٌ مرةً أخرى"})
        self.assertEqual(code, 429, body)
        self.assertIn("الفجوةُ", body["error"])

    def test_alert_is_placed_at_the_head_of_the_queue(self):
        # لا عاملَ هنا: القياسُ على الطابورِ نفسِهِ، ومن يستهلكُهُ يُفسِدُ القياسَ.
        bridge._queue.append({"to": "963944111111", "text": "رسالةُ مشتركٍ", "kind": "send",
                              "status": "pending", "error": "", "event": threading.Event()})
        code, _ = self.post("/notify", {"severity": "critical", "text": "انقطاعٌ واسعٌ"})
        self.assertEqual(code, 200)
        self.assertEqual(bridge._queue[0]["kind"], "notify",
                         "الإنذارُ اصطفَّ خلفَ رسائلِ المشتركين")
        self.assertEqual(bridge._queue[1]["to"], "963944111111")

    def test_health_does_not_leak_the_admin_number(self):
        with urllib.request.urlopen(f"http://127.0.0.1:{self.port}/health", timeout=5) as r:
            text = r.read().decode("utf-8")
        self.assertIn('"admin_number_set": true', text)
        self.assertNotIn(ADMIN, text)

    def test_unknown_severity_is_refused(self):
        code, body = self.post("/notify", {"severity": "dramatic", "text": "..."})
        self.assertEqual(code, 400, body)

    def test_empty_text_is_refused(self):
        code, body = self.post("/notify", {"severity": "critical", "text": "   "})
        self.assertEqual(code, 400, body)

    def test_an_over_length_alert_is_refused_at_the_door_and_counted(self):
        """السقفُ إلقاءٌ لا تأجيلٌ: لا بدَّ أن يُرىَ جوابٌ صريحٌ وعدٌّ، لا صمتٌ أخضرُ."""
        before = bridge._stats.get("oversize_refused", 0)
        silent_before = bridge._stats.get("notify_suppressed", 0)
        code, body = self.post("/notify", {"severity": "warning", "text": "انقطاعٌ " * 800})
        self.assertEqual(code, 400, body)
        self.assertIn("الحدّ", body["error"])
        self.assertEqual(_OUT, [], "خرجَ نصٌّ ردَّهُ الجسرُ")
        self.assertEqual(len(bridge._queue), 0, "جلسَ المرفوضُ في الطابورِ ينتظرُ عاملةً")
        self.assertEqual(bridge._stats["oversize_refused"], before + 1,
                         "رُفِضَ الإنذارُ بحجمِهِ ولا عدَّ يسألُهُ أحدٌ")
        self.assertEqual(bridge._stats["notify_suppressed"], silent_before,
                         "عُدَّ الرفضُ بحجمِهِ إسكاتاً — والسببانِ مختلفانِ")
        self.assertEqual(bridge._notify_today, 0, "حُرقَ مكانٌ يوميٌّ لإنذارٍ لم يصطفَّ")

    def test_the_longest_text_the_door_accepts_really_delivers(self):
        """الحدُّ يُحسَبُ معَ وسمِ المستوىِ: آخرُ نصٍّ يدخلُ يجبُ أن يخرجَ لا أن يُبتَرَ."""
        self.start_worker()
        prefix = f"[إنذارُ {bridge.NOTIFY_LABELS['warning']}] "
        code, body = self.post("/notify", {"severity": "warning",
                                           "text": "س" * (bridge.MAX_TEXT - len(prefix))})
        self.assertEqual(code, 200, body)
        self.assertTrue(self.drain(1), f"لم يخرجِ الإنذارُ عندَ الحدِّ: {_OUT}")
        self.assertEqual(len(_OUT[0][1]), bridge.MAX_TEXT)

    def test_an_over_length_customer_message_is_counted_too(self):
        """بابُ المشتركينَ نفسُ السقفِ، فلا يبقى الإلقاءُ فيهِ بلا شاهدٍ."""
        before = bridge._stats.get("oversize_refused", 0)
        code, body = self.post("/send", {"to": "963944111111",
                                         "text": "x" * (bridge.MAX_TEXT + 1)})
        self.assertEqual(code, 400, body)
        self.assertEqual(bridge._stats["oversize_refused"], before + 1)
        self.assertEqual(len(bridge._queue), 0)

    def test_notify_is_inert_without_an_admin_number(self):
        original = bridge.ADMIN_NUMBER
        bridge.ADMIN_NUMBER = ""
        try:
            code, body = self.post("/notify", {"severity": "critical", "text": "..."})
            self.assertEqual(code, 503, body)
            self.assertIn("WA_ADMIN_NUMBER", body["error"])
        finally:
            bridge.ADMIN_NUMBER = original

    def test_send_door_still_speaks_the_old_contract(self):
        """البابُ القديمُ لا يتغيّرُ عقدُهُ: {to,text} كما كانَ قبلَ إضافةِ الإنذارِ."""
        self.start_worker()
        code, body = self.post("/send", {"to": "963944111222", "text": "مرحباً"})
        self.assertEqual(code, 200, body)
        self.assertEqual(body["status"], "sent")
        self.assertEqual(_OUT, [("963944111222", "مرحباً")])


class PeerAllowlistTest(unittest.TestCase):
    def setUp(self):
        self.original = bridge.NOTIFY_NETS
        bridge.NOTIFY_NETS = bridge._parse_nets("127.0.0.0/8,::1")

    def tearDown(self):
        bridge.NOTIFY_NETS = self.original

    def test_loopback_only_by_default(self):
        self.assertTrue(bridge._peer_allowed("127.0.0.1"))
        self.assertTrue(bridge._peer_allowed("::1"))
        self.assertFalse(bridge._peer_allowed("172.18.0.5"),
                         "جارٌ على شبكةِ دوكرَ مرَّ من بابِ الإنذارِ")
        self.assertFalse(bridge._peer_allowed("8.8.8.8"))
        self.assertFalse(bridge._peer_allowed("ليس-عنواناً"))

    def test_a_broken_cidr_falls_back_to_loopback(self):
        """CIDRٌ معطوبٌ لا يفتحُ البابَ كلَّهُ ولا يُغلقُ الجسرَ — يُردُّ إلى loopback."""
        nets = bridge._parse_nets("172.16.0.0/33,خطأٌ")
        # "::1" عنوانٌ لا شبكةٌ، فـ ip_network يضيف القناعَ الكاملَ نفسِهِ:: ::1/128
        self.assertEqual([str(n) for n in nets], ["127.0.0.0/8", "::1/128"])


class DoorSourceTest(unittest.TestCase):
    def test_forwarded_header_cannot_change_the_peer(self):
        """الحكمُ على `client_address` لا على ترويسةٍ: لا يقرَأُ الجسرُ ما يكتبُهُ العميلُ.

        النصُّ يذكرُ X-Forwarded-For مرّتينِ في الشرحِ (لماذا لا تُقرَأُ)، فالغبارُ ليسَ
        غيابَ الكلمةِ بل غيابُ نداءِ القراءةِ: الترويساتُ المقروءُ وحدَها ما يُحكمُ عليهِ.
        """
        path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "bridge.py")
        with io.open(path, encoding="utf-8") as source_file:
            source = source_file.read()
        read_headers = re.findall(r'self\.headers\.get\(\s*"([^"]+)"', source)
        self.assertEqual(sorted(read_headers), ["Authorization", "Content-Length"],
                         "ترويسةٌ جديدةٌ صارتْ تُقرَأُ — المنبعُ لم يعدْ عنوانَ الاتصالِ")
        self.assertIn("self.client_address[0]", source)
        self.assertIn("_peer_allowed(peer)", source)


class _Response:
    """شبهَ استجابةِ HTTP بلا شبكةٍ: readٌ وstatusٌ وسياقٌ يُغلَقُ بلا نداءٍ حقيقيٍّ."""

    def __init__(self, body):
        self._body = body
        self.status = 200

    def read(self):
        return self._body

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False


class AlertPathTest(unittest.TestCase):
    """عقدُ الطريقِ من الفحصِ على المضيفِ إلى البابِ في الحاويةِ — يُقرَأُ لا يُنفَّذُ.

    السكربتاتُ تُنفَّذُ على السيرفرِ لا هنا، فما يُثبَتُ في هذا الفحصِ هو أنَّهُ لا
    يُطفئُ نفسَهُ ولا يفتحُ باباً ولا يحذفُ قرصاً: ألفاظٌ معلومةٌ في ملفاتٍ معلومةٍ.
    """

    def read(self, *parts):
        path = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), *parts)
        with io.open(path, encoding="utf-8") as script_file:
            return script_file.read()

    def test_the_door_is_reached_from_inside_the_container(self):
        door = self.read("Scripts", "notify-wa.sh")
        self.assertIn("docker exec -i", door)
        self.assertIn("/app/notify_cli.py", door)
        # المفتاحُ من بيئةِ الحاويةِ: لا تمريرُهُ في أوامرَ تُرى في ps ولا طباعتُها.
        self.assertNotIn("BRIDGE_TOKEN=", door)
        self.assertIn("غيرُ عاملةٍ", door)

    def test_ships_inside_the_bridge_image(self):
        dockerfile = self.read("wa-bridge", "Dockerfile")
        self.assertIn("COPY bridge.py notify_cli.py", dockerfile)

    def test_the_explorer_checks_never_delete_and_always_report(self):
        for name in ("cert-expiry-check.sh", "disk-check.sh"):
            script = self.read("Scripts", name)
            self.assertIn("notify-wa.sh", script)
            self.assertNotIn("rm -", script)
            self.assertIn("WA_NOTIFY", script)
        cert = self.read("Scripts", "cert-expiry-check.sh")
        self.assertIn("openssl s_client", cert)
        self.assertIn("CERT_WARN_DAYS", cert)
        disk = self.read("Scripts", "disk-check.sh")
        self.assertIn("DISK_WARN_PERCENT", disk)
        self.assertIn("df -Pi", disk)

    def test_the_shipped_summary_cap_stays_under_the_door(self):
        """3,900 ليستْ ذوقاً: ملخّصُ الفحصِ + وسمُ الجسرِ يجبُ أن يمرَّا بلا إلقاءٍ."""
        review = self.read("Scripts", "audit-weekly-review.sh")
        match = re.search(r"AUDIT_TEXT_MAX:-([0-9]+)", review)
        self.assertTrue(match, "اختفى سقفُ الملخّصِ من السكربتِ — لا شيءَ يربطُهُ بالجسرِ")
        cap = int(match.group(1))
        longest_prefix = max(len(f"[إنذارُ {label}] ") for label in bridge.NOTIFY_LABELS.values())
        self.assertLess(cap + longest_prefix, bridge.MAX_TEXT,
                        "الملخّصُ الأسبوعيُّ وسَمُهُ يصيرانِ معاً فوقَ سقفِ البابِ، "
                        "فتُرمَى مراجعةُ التدقيقِ عندَ الجسرِ ولا تصلُ المشغّلَ أبداً.")


class NotifyCliTest(unittest.TestCase):
    """الزبونُ الذي يركبُ مع الجسرِ: المفتاحُ من البيئةِ، النصُّ من stdin، لا argv."""

    def setUp(self):
        self.sent = []
        self.reply = {"ok": True, "status": "queued"}
        self.http_code = 200
        self.real_urlopen = notify_cli.urllib.request.urlopen

        def fake(request, timeout=None):
            self.sent.append(request)
            body = json.dumps(self.reply, ensure_ascii=False).encode("utf-8")
            if self.http_code != 200:
                raise urllib.error.HTTPError("http://127.0.0.1/notify", self.http_code,
                                             "refused", {}, io.BytesIO(body))
            return _Response(body)

        notify_cli.urllib.request.urlopen = fake
        self.real_token = os.environ.get("BRIDGE_TOKEN")
        os.environ["BRIDGE_TOKEN"] = "cli-token-0123456789"

    def tearDown(self):
        notify_cli.urllib.request.urlopen = self.real_urlopen
        if self.real_token is None:
            del os.environ["BRIDGE_TOKEN"]
        else:
            os.environ["BRIDGE_TOKEN"] = self.real_token

    def run_cli(self, severity, text):
        real_stdin = sys.stdin
        sys.stdin = io.StringIO(text)
        try:
            return notify_cli.main(["notify_cli.py", severity])
        finally:
            sys.stdin = real_stdin

    def test_the_token_rides_the_header_never_the_command_line(self):
        self.assertEqual(self.run_cli("warning", "الشهادةُ تنتهي"), notify_cli.EXIT_OK)
        request = self.sent[0]
        self.assertEqual(request.full_url, "http://127.0.0.1:8099/notify")
        self.assertEqual(request.get_header("Authorization"), "Bearer cli-token-0123456789")
        payload = json.loads(request.data.decode("utf-8"))
        self.assertEqual(payload, {"severity": "warning", "text": "الشهادةُ تنتهي"})

    def test_a_suppressed_alert_is_not_reported_as_a_failure(self):
        # الجسرُ قالَ «سمعتُ هذا قبلَ ساعةٍ» — السلسلةُ سليمةٌ، وإعادةُ المحاولةِ صخبٌ.
        self.reply = {"ok": False, "status": "suppressed", "error": "تكرارٌ"}
        self.http_code = 429
        self.assertEqual(self.run_cli("critical", "القاعدةُ ساقطةٌ"), notify_cli.EXIT_OK)

    def test_a_refusal_without_reason_is_a_failure(self):
        self.reply = {"ok": False, "error": "المصدرُ غيرُ مسموحٍ له بالإنذارِ"}
        self.http_code = 403
        self.assertEqual(self.run_cli("critical", "من مصدرٍ بعيدٍ"), notify_cli.EXIT_FAILED)

    def test_empty_stdin_sends_nothing(self):
        self.assertEqual(self.run_cli("warning", "   \n "), notify_cli.EXIT_EMPTY)
        self.assertEqual(self.sent, [])

    def test_missing_token_keeps_the_door_shut(self):
        del os.environ["BRIDGE_TOKEN"]
        self.assertEqual(self.run_cli("warning", "نسخةٌ لم تكتملْ"), notify_cli.EXIT_FAILED)
        self.assertEqual(self.sent, [])


if __name__ == "__main__":
    unittest.main(verbosity=2)
