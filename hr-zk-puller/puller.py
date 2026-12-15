#!/usr/bin/env python3
"""
عاملُ سحبِ بصماتِ ZKTeco: يدخلُ إلى الجهازِ على منفذ 4370، يقرأُ سجلَّ الحضورِ
كلَّه، ويدفعُ منه ما لم يُرسَل بعدُ إلى بوابةِ الاستقبالِ في المنصة. يعملُ في
حاويةٍ على شبكةِ المضيفِ بجوارِ نفقِ WireGuard، ويعملُ كما هو على كمبيوترِ
المكتبِ إذا لم يكن الجهازُ داخلَ النفقِ (نفسُ الملفِ، عنوانُ API آخر).

التكرارُ يُمنَعُ مرتين: هنا لا يُعادُ إرسالُ ما سبقَ نجاحُه (ملفُ مؤشّرٍ محلي)،
وفي الخادمِ فهرسٌ فريدٌ على (الجهاز، معرّفُ السجل) يردُّ أيَّ إعادةٍ مهما كانَ سببُها.

كلُّ الإعدادِ من البيئةِ أو من pull.env المجاورِ للملف. لا يُطبعُ المفتاحُ أبداً.
"""

import json
import os
import signal
import sys
import time
import urllib.error
import urllib.request
from datetime import datetime, timedelta
from pathlib import Path

try:
    from zk import ZK
except ImportError:
    print("pyzk غير مثبّت: pip install pyzk", flush=True)
    sys.exit(2)

BASE_DIR = Path(__file__).resolve().parent
STOPPING = False


def load_env_file(path):
    """pull.env اختياري: KEY=VALUE سطراً سطراً، ولا يتقدّم على بيئةٍ مضبوطةٍ أصلاً."""
    if not path.is_file():
        return
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, value = line.split("=", 1)
        key = key.strip()
        if key and key not in os.environ:
            os.environ[key] = value.strip().strip('"').strip("'")


load_env_file(BASE_DIR / "pull.env")

API_BASE = os.environ.get("HR_API_BASE", "http://127.0.0.1:5000").rstrip("/")
INGEST_KEY = os.environ.get("HR_INGEST_KEY", "").strip()
POLL_SECONDS = max(30, int(os.environ.get("POLL_SECONDS", "300")))
HTTP_TIMEOUT = max(5, int(os.environ.get("HR_HTTP_TIMEOUT", "30")))
ZK_TIMEOUT = max(3, int(os.environ.get("ZK_TIMEOUT", "10")))
ZK_IP = os.environ.get("ZK_IP", "").strip()
ZK_DEVICE_ID = os.environ.get("ZK_DEVICE_ID", "").strip()
ZK_COMM_KEY_RAW = os.environ.get("ZK_COMM_KEY", "").strip()
BATCH_SIZE = max(1, min(5000, int(os.environ.get("ZK_BATCH_SIZE", "1000"))))
CURSOR_FILE = Path(os.environ.get("CURSOR_FILE", str(BASE_DIR / "cursor.json")))
OVERLAP = timedelta(days=1)
# ساعةُ الجهاز قد تقفزُ إلى سنةٍ قادمةٍ فتُكتب بصمةٌ بتاريخٍ مستقبليّ. لو حُسبَ
# المؤشّرُ منها لَتَقدَّمَ إلى 2027 وصارَ كلُّ بصمةٍ حقيقيةٍ «أقدمَ من الحدّ» فلا
# تُسحَبُ أبداً. نُهملُ ما يزيدُ على ساعتين في المستقبل، ونُبقي الحدّ صالحاً.
FUTURE_TOLERANCE = timedelta(hours=2)


def log(message):
    print(f"[{datetime.now():%Y-%m-%d %H:%M:%S}] {message}", flush=True)


def api_call(method, path, payload=None):
    url = f"{API_BASE}{path}"
    data = None if payload is None else json.dumps(payload, ensure_ascii=False).encode("utf-8")
    request = urllib.request.Request(url, data=data, method=method)
    request.add_header("X-Hr-Ingest-Key", INGEST_KEY)
    if data is not None:
        request.add_header("Content-Type", "application/json; charset=utf-8")

    try:
        with urllib.request.urlopen(request, timeout=HTTP_TIMEOUT) as response:
            body = json.loads(response.read().decode("utf-8"))
    except urllib.error.HTTPError as error:
        detail = ""
        try:
            detail = json.loads(error.read().decode("utf-8")).get("message", "")
        except Exception:
            pass
        raise RuntimeError(detail or f"HTTP {error.code} من {path}")
    except urllib.error.URLError as error:
        raise RuntimeError(f"تعذّر الوصول إلى السيرفر: {error.reason}")

    if not body.get("success"):
        raise RuntimeError(body.get("message") or f"رفض السيرفر الطلب على {path}")
    return body.get("data")


def read_comm_key():
    if not ZK_COMM_KEY_RAW:
        return 0
    if not ZK_COMM_KEY_RAW.isdigit():
        raise SystemExit("ZK_COMM_KEY يجب أن يكون أرقاماً فقط (Comm Key على الجهاز)")
    return int(ZK_COMM_KEY_RAW)


def load_cursors():
    try:
        return json.loads(CURSOR_FILE.read_text(encoding="utf-8")).get("devices", {})
    except (OSError, ValueError):
        return {}


def save_cursors(cursors):
    CURSOR_FILE.parent.mkdir(parents=True, exist_ok=True)
    temporary = CURSOR_FILE.with_suffix(".tmp")
    temporary.write_text(json.dumps({"devices": cursors}, ensure_ascii=False), encoding="utf-8")
    temporary.replace(CURSOR_FILE)


def punch_type(record):
    # punch: 0 دخول، 1 خروج؛ وأي رمزٍ آخر يبقى Unknown حتى لا يُختلقُ معنى
    return {0: "In", 1: "Out"}.get(record.punch, "Unknown")


def external_id(record):
    return f"zk:{record.user_id}:{record.timestamp:%Y%m%d%H%M%S}:{record.punch}"


def describe_error(error):
    text = str(error)
    lowered = text.lower()
    if "unauthenticated" in lowered or "unauth" in lowered:
        return "الجهاز يطلب مفتاح اتصال (Comm Key) — اضبط ZK_COMM_KEY"
    if "reach" in lowered:
        return "تعذّر الوصول إلى الجهاز على الشبكة"
    if "timeout" in lowered or "timed out" in lowered:
        return "انتهت مهلة الاتصال بمنفذ 4370"
    return f"فشل الاتصال بالجهاز: {text}"[:300]


def report_status(device_id, ok, message):
    try:
        api_call("POST", "/api/hr/ingest/status", {
            "deviceId": device_id,
            "ok": ok,
            "message": message if message else None,
        })
    except Exception as error:
        log(f"تعذّر إبلاغ السيرفر عن حالة الجهاز #{device_id}: {error}")


def pull_device(device, comm_key, cursors):
    device_id = device["id"]
    ip = ZK_IP or device.get("ipAddress")
    port = int(device.get("port") or 4370)

    if not ip:
        report_status(device_id, False, "الجهاز بلا عنوان IP في بطاقته")
        log(f"الجهاز #{device_id} بلا عنوان — لا سحب")
        return

    log(f"الجهاز #{device_id} ({device.get('name')}) على {ip}:{port} — اتصال…")
    connector = ZK(ip, port=port, timeout=ZK_TIMEOUT, password=comm_key,
                   force_udp=False, ommit_ping=True)

    try:
        connection = connector.connect()
        try:
            records = connection.get_attendance()
        finally:
            try:
                connection.disconnect()
            except Exception:
                pass
    except Exception as error:
        message = describe_error(error)
        log(f"الجهاز #{device_id}: {message}")
        report_status(device_id, False, message)
        return

    floor = None
    previous = cursors.get(str(device_id))
    if previous:
        try:
            floor = datetime.fromisoformat(previous) - OVERLAP
        except ValueError:
            floor = None

    selected = [r for r in records if r.timestamp
                and r.timestamp <= datetime.now() + FUTURE_TOLERANCE
                and (floor is None or r.timestamp >= floor)]
    future = [r for r in records if r.timestamp
              and r.timestamp > datetime.now() + FUTURE_TOLERANCE]
    if future:
        log(f"الجهاز #{device_id}: تجاهل {len(future)} بصمة بتاريخ مستقبلي "
            f"(أقصاها {max(r.timestamp for r in future):%Y-%m-%d %H:%M:%S}) — اضبط ساعة الجهاز")
    selected.sort(key=lambda r: r.timestamp)

    seen = set()
    unique = []
    for record in selected:
        identifier = external_id(record)
        if identifier in seen:
            continue
        seen.add(identifier)
        unique.append(record)

    saved_total = skipped_total = unmatched_total = 0
    newest = None
    for start in range(0, len(unique), BATCH_SIZE):
        batch = unique[start:start + BATCH_SIZE]
        punches = [{
            "pin": str(record.user_id),
            "time": record.timestamp.isoformat(),
            "type": punch_type(record),
            "externalId": external_id(record),
        } for record in batch]

        try:
            result = api_call("POST", "/api/hr/ingest/punches", {
                "deviceId": device_id,
                "punches": punches,
            })
        except Exception as error:
            message = f"تعذّر رفع البصمات: {error}"[:300]
            log(f"الجهاز #{device_id}: {message}")
            report_status(device_id, False, message)
            return

        saved_total += result.get("saved", 0)
        skipped_total += result.get("skipped", 0)
        unmatched_total += result.get("unmatched", 0)
        newest = batch[-1].timestamp
        if newest:
            cursors[str(device_id)] = newest.isoformat()
            save_cursors(cursors)

    message = (f"{len(records)} بصمة على الجهاز | {saved_total} جديدة | "
               f"{skipped_total} مكررة | {unmatched_total} بلا موظف مطابق")
    log(f"الجهاز #{device_id}: {message}")
    report_status(device_id, True, None)


def sleep_in_slices(seconds):
    end = time.monotonic() + seconds
    while not STOPPING and time.monotonic() < end:
        time.sleep(min(2, end - time.monotonic()))


def main():
    global STOPPING

    if len(INGEST_KEY) < 32:
        print("HR_INGEST_KEY مطلوب (32 حرفاً على الأقل) — نفسُ المفتاحِ المضبوطِ على السيرفر", flush=True)
        sys.exit(2)

    once = "--once" in sys.argv[1:]
    comm_key = read_comm_key()

    def stop(_signum, _frame):
        global STOPPING
        STOPPING = True

    signal.signal(signal.SIGTERM, stop)
    signal.signal(signal.SIGINT, stop)

    log(f"بدء عامل السحب: {API_BASE} | كل {POLL_SECONDS} ثانية")
    while not STOPPING:
        cursors = load_cursors()
        try:
            devices = (api_call("GET", "/api/hr/ingest/devices") or {}).get("items", [])
        except Exception as error:
            log(f"تعذّر جلب قائمة الأجهزة: {error}")
            devices = []

        for device in devices:
            if STOPPING:
                break
            if ZK_DEVICE_ID and str(device.get("id")) != ZK_DEVICE_ID:
                continue
            if not device.get("pullable"):
                log(f"الجهاز #{device.get('id')} غير قابل للسحب (بلا عنوان) — يُتخطّى")
                continue
            pull_device(device, comm_key, cursors)

        if once:
            break
        sleep_in_slices(POLL_SECONDS)

    log("توقّف عامل السحب")


if __name__ == "__main__":
    main()
