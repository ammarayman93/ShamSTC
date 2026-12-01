#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""مولّدُ جلساتِ RADIUS محاكاةً — لتحليلاتِ التطويرِ لا للإنتاج (#123).

لماذا يوجد؟ لوحةُ الاستهلاكِ وكاشفُ الشذوذِ (#124) ونموذجُ التنبؤِ بالانقطاعِ (#125)
لا تُمتَحَن على قاعدةٍ فيها ثلاثةُ مشتركينَ لم يشاهدوا شيئاً. المولّدُ يبني تاريخاً
يشبه الحقيقة: منحنىً يومياً، فرقُ أسبوعٍ وعطلة، بصمةُ سرعةٍ لكلِّ مشترك، وانقطاعاتٌ
محقونةٌ يعرفُها الكاشف.

لماذا يستحيلُ استعمالُه خطأً على سيرفرٍ حيّ؟ أربعُ طبقاتٍ لا واحدة:

  1. لا يكتبُ إلا في `radacct` — لا فواتيرَ ولا بطاقاتِ مشتركينَ ولا قيوداً، فلو انقلبت
     نيّةُ المشغّلِ لما لمسَ مالاً.
  2. اسمُ القاعدةِ يُقرأ من السيرفرِ بعدَ الاتصالِ (``SELECT DATABASE()``) ويُقارَنُ بما
     طلبتَه: سلسلةُ اتصالٍ تُحالُ إلى مكانٍ آخرَ لا تمرّ.
  3. الأسماءُ الحيّةُ مرفوضةٌ بذاتِها (`isp_system` …) وكلُّ ما يسمّيهِ `DB_NAME` في
     `.env`؛ وقاعدةٌ لا تشبهُ وعاءَ رميٍ تحتاجُ تأكيداً ثانياً بكتابتِها مرّتين.
  4. كلمةُ المرورِ من البيئةِ وحدَها: لا خيارَ ``--password`` هنا، لأنَّ السرَّ في سطرِ
     الأوامرِ يقرأُه كلُّ من كتبَ ``ps`` ويبقى في سجلِّ الصدفة.

كلُّ سطرٍ يولّدُه يحملُ ختماً في `acctsessionid` (`SYNTH-<stamp>-…`)، فالتنظيفُ DELETE
واحدٌ لا حدسٌ «هذا يشبهُ بياناتِ تجربة». الأنماطُ المحقونةُ (spike/stale/flap/ghost)
تحملُ وسمَها في نفسِ الختمِ لأنَّ `radacct` لا عمودَ فيه للملاحظاتِ — ولا يجوزُ اختراعُ
واحدٍ لأجلِ أداةٍ تطويرية.
"""
from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import os
import random
import re
import sys
from dataclasses import dataclass
from pathlib import Path

try:
    import pymysql
    import pymysql.cursors
except ImportError as exc:  # pragma: no cover
    raise SystemExit("تحتاجُ الأداةُ PyMySQL: pip install -r analytics-service/requirements.txt") from exc

STAMP_RE = re.compile(r"^[A-Za-z0-9_]{1,24}$")
DB_IDENT_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_$]{0,63}$")

# الأسماءُ التي نعرفُ أنَّ قاعدةَ نشرٍ تسكنُها. القائمةُ قصيرةٌ لأنَّ الحصنَ الحقيقيَّ هو
# الشرطُ المقابلُ (اسمٌ على قالبِ الرميِ أو تأكيدٌ مزدوج)، لا هذه الكلماتُ ذاتُها.
PROTECTED_DATABASES = frozenset({
    "isp_system", "isp", "isp_prod", "production", "radius", "radius_prod",
    "shamstc", "sham", "isp_live",
})

# ما يبدو قاعدةَ تطويرٍ عندَ قراءةِ اسمِه وحده.
THROWAWAY_RE = re.compile(
    r"^(?:isp_)?(?:synth|probe|tmp|test|dev|sandbox|fixture|analytics)[a-z0-9_]*$", re.I)

INSERT_SQL = """INSERT INTO radacct
  (acctsessionid, acctuniqueid, username, realm, nasipaddress, nasportid, nasporttype,
   acctstarttime, acctupdatetime, acctstoptime, acctinterval, acctsessiontime, acctauthentic,
   connectinfo_start, connectinfo_stop, acctinputoctets, acctoutputoctets,
   calledstationid, callingstationid, acctterminatecause, servicetype, framedprotocol,
   framedipaddress)
VALUES (%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s)"""

# موضعُ العمودينِ اللذينِ يرفعُهما حقنُ spike داخلَ صفِّ الإدراجِ (0-based)
COL_BYTES_IN = 15
COL_BYTES_OUT = 16
COL_USERNAME = 2


class GuardError(RuntimeError):
    """الحارسُ رفض — رسالةٌ عربيةٌ تقولُ ما ينقصُ الأمرَ لا أنَّ الأمرَ خاطئ."""


def env_database_names(env_file: Path | None = None) -> set[str]:
    """أسماءُ القواعدِ التي يسمّيها ملفُ النشرِ نفسُه — فهي حيّةٌ بحكمِ التعريف.

    لا يُقرأُ إلا `DB_NAME`: بقيةُ المفاتيحِ أسرارٌ، واستخراجُ سرٍّ لتوليدِ بياناتٍ
    تجريبيةٍ هو بالضبطِ العادةُ التي يجبُ أن تموت.
    """
    path = env_file if env_file is not None else Path(__file__).resolve().parents[1] / ".env"
    out: set[str] = set()
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return out
    for line in text.splitlines():
        m = re.match(r"\s*(?:export\s+)?DB_NAME\s*=\s*(.+?)\s*$", line)
        if not m:
            continue
        raw = m.group(1).strip()
        if raw[:1] in ("'", '"') and raw[:1] == raw[-1:]:
            raw = raw[1:-1]
        # `KEY=   # comment` كان يقرأُ التعليقَ قيمةً في compose — هنا يُرمى الفضول.
        raw = raw.split("#", 1)[0].strip()
        if raw:
            out.add(raw)
    return out


def guard_database(requested: str, live: str, allow_any: bool, confirmed: str,
                   extra_protected: set[str] | None = None) -> None:
    """يرفعُ GuardError إن لم تكنِ القاعدةُ وعاءً رَميًّا صريحاً."""
    protected = set(PROTECTED_DATABASES) | {d.lower() for d in (extra_protected or set())}

    if not DB_IDENT_RE.match(requested or ""):
        raise GuardError(f"اسمُ القاعدة «{requested}» ليس معرّفاً صالحاً — مرّر --database اسماً بلا رموز")
    if requested.lower() != live.lower():
        raise GuardError(
            f"طلبتَ «{requested}» والسيرفرُ يقولُ إنَّ الاتصالَ على «{live}» — "
            "سلسلةُ اتصالٍ أو متغيّرُ بيئةٍ يحيلُ إلى قاعدةٍ أخرى؛ لا كتابةَ قبلَ أن يتطابقا")
    if live.lower() in protected:
        raise GuardError(
            f"«{live}» اسمُ قاعدةِ نشرٍ — المولّدُ لا يكتبُ في الإنتاجِ ولو طُلبَ منه ذلك. "
            "أنشئ قاعدةً باسمٍ على قالبِ الرميِ (isp_synth123 مثالاً)")
    if not THROWAWAY_RE.match(live) and not allow_any:
        raise GuardError(
            f"«{live}» لا يشبه قاعدةً رَميًّا (isp_synth… أو …_probe… أو tmp_…). "
            f"إن كنتَ متأكداً فمرّر --allow-any-database --confirm {live}")
    if allow_any and confirmed != live:
        raise GuardError(f"--allow-any-database بلا تأكيدٍ مطابق: أعدِ الاسمَ مرّتين — --confirm {live}")


@dataclass
class Profile:
    """بصمةُ مشتركٍ واحدٍ — لماذا يتصلُ وقتَ الغداءِ ولا يتصلُ فجرَ الثلاثاء."""
    username: str
    peak_hour: float
    spread: float
    night_factor: float
    sessions_per_day: float
    avg_minutes: float
    mbps: float
    reconnect_rate: float
    activity: float
    nas_ip: str
    framed_ip: str
    mac: str


def make_profiles(count: int, rng: random.Random, nas_pool: list[str]) -> list[Profile]:
    profiles: list[Profile] = []
    for i in range(1, count + 1):
        bare = f"synth{i:04d}"
        digest = hashlib.md5(bare.encode()).digest()
        kind = rng.random()
        if kind < 0.15:                       # ليليٌّ/داخليٌّ: اتصالٌ طويلٌ بلا انتظام
            peak, spread, night = 2.0, 4.0, 0.85
            sessions, avg_min = 1.6, rng.uniform(120, 420)
        elif kind < 0.5:                      # منزليٌّ مسائي
            peak, spread, night = 20.5, 2.4, 0.08
            sessions, avg_min = rng.uniform(1.5, 4.0), rng.uniform(35, 140)
        elif kind < 0.8:                      # نهارُ الدوام
            peak, spread, night = 13.0, 3.5, 0.12
            sessions, avg_min = rng.uniform(2.0, 5.5), rng.uniform(20, 90)
        else:                                 # قليلُ الاستعمال
            peak, spread, night = 18.0, 3.0, 0.05
            sessions, avg_min = rng.uniform(0.3, 1.1), rng.uniform(10, 40)
        profiles.append(Profile(
            username=f"{bare}@sham.net",
            peak_hour=peak,
            spread=spread,
            night_factor=night,
            sessions_per_day=sessions,
            avg_minutes=avg_min,
            mbps=max(0.4, rng.lognormvariate(2.3, 0.75)),
            reconnect_rate=0.02 + 0.16 * rng.random(),
            activity=min(1.0, 0.55 + 0.5 * rng.random()),
            nas_ip=rng.choice(nas_pool),
            framed_ip=f"10.64.{digest[0] % 64}.{10 + digest[1] % 240}",
            mac=":".join(f"{b:02X}" for b in (0xAA, digest[2], digest[3], digest[4], digest[5], digest[6])),
        ))
    return profiles


def hour_weight(hour: int, p: Profile, weekend: bool) -> float:
    """كثافةُ الاحتمالِ في ساعةٍ: فجوةٌ غاوسيةٌ حولَ ذروتِه مع أرضيةٍ ليلية."""
    d = min(abs(hour - p.peak_hour), 24 - abs(hour - p.peak_hour)) / p.spread
    base = 0.9 ** (d * d)
    late = p.night_factor * (0.6 if hour >= 23 or hour <= 5 else 0.25)
    return base + late + (0.25 if weekend else 0.0)


def draw_start(rng: random.Random, day: dt.date, p: Profile) -> dt.datetime:
    """بدايةُ جلسةٍ بالعينةِ بالرفضِ لا بتكاملِ المنحنى: أبسطُ وأدقُّ مما يكفي."""
    weekend = day.weekday() >= 5
    for _ in range(64):
        hour = rng.randrange(24)
        if rng.random() < hour_weight(hour, p, weekend) / 1.6:
            return (dt.datetime.combine(day, dt.time())
                    + dt.timedelta(hours=hour, minutes=rng.randrange(60), seconds=rng.randrange(60)))
    return (dt.datetime.combine(day, dt.time())
            + dt.timedelta(hours=int(p.peak_hour) % 24, minutes=rng.randrange(60)))


CAUSES = [("User-Request", 0.34), ("Idle-Timeout", 0.26), ("Lost-Carrier", 0.14),
          ("Session-Timeout", 0.10), ("Admin-Reset", 0.04), ("Unknown", 0.04),
          ("RADIUS-Request", 0.03), ("Session-Block", 0.02), ("Finished-Address", 0.02),
          ("CLUSTER-OWNER-SESSION-DELETE", 0.01)]


def pick_cause(rng: random.Random) -> str:
    x = rng.random() * sum(w for _, w in CAUSES)
    for name, w in CAUSES:
        if x <= w:
            return name
        x -= w
    return "User-Request"


def session_row(stamp: str, seq: int, p: Profile, start: dt.datetime, minutes: float,
                rng: random.Random, open_row: bool = False, tag: str = "") -> tuple:
    seconds = max(15, int(minutes * 60))
    stop = None if open_row else start + dt.timedelta(seconds=seconds)
    # البصمةُ تُحتسَبُ على وقتِ الاتصالِ لا على سرعةِ الخطِّ النظرية: نصفُ المودمِ لا
    # يسحبُ الميغابتَ كاملَ الثانيةِ الواحدة.
    duty = 0.42 + 0.5 * rng.random()
    octets_in = int(p.mbps * 1_000_000 / 8 * seconds * duty)
    octets_out = int(octets_in * (0.62 + 0.5 * rng.random()))
    ident = hashlib.md5(f"{stamp}|{seq}|{p.username}|{tag}".encode()).hexdigest()[:32]
    sid = f"SYNTH-{stamp}-{tag}{seq:07d}" if tag else f"SYNTH-{stamp}-{seq:07d}"
    rate = f"{max(1, int(p.mbps))}M/{max(1, int(p.mbps))}M 0 0"
    return (
        sid[:64], ident, p.username, "sham.net", p.nas_ip, str(seq % 24 + 1), "Virtual-User",
        start, stop or start, stop, 60 if not open_row else 300, seconds, "RADIUS",
        rate, None, octets_in, octets_out,
        f"AP-{p.nas_ip.rsplit('.', 1)[-1]}", p.mac,
        "" if open_row else pick_cause(rng), "Framed-Protocol", "PPP", p.framed_ip,
    )


def table_exists(cur, name: str) -> bool:
    cur.execute(
        "SELECT COUNT(*) AS c FROM information_schema.tables "
        "WHERE table_schema = DATABASE() AND table_name = %s", (name,))
    return bool((cur.fetchone() or {}).get("c"))


def generate(conn, profiles: list[Profile], days: int, stamp: str, rng: random.Random,
             end_day: dt.date, anomalies: bool, batch: int, cap: int, say) -> tuple[int, dict]:
    with conn.cursor() as cur:
        if not table_exists(cur, "radacct"):
            raise GuardError("لا جدولَ radacct في هذه القاعدة — طبّق مخطّط RADIUS أولاً "
                             "(infra/mysql/03-radius-schema.sh)")

    seq = 0
    written = 0
    stopped_at_cap = False
    counters = {"spike": 0, "stale": 0, "flap": 0, "ghost": 0, "open": 0}
    buf: list[tuple] = []

    def flush() -> None:
        nonlocal written
        if not buf:
            return
        with conn.cursor() as cur:
            cur.executemany(INSERT_SQL, buf)
        conn.commit()
        written += len(buf)
        buf.clear()
        say(f"… {written} جلسة")

    for d in range(days):
        day = end_day - dt.timedelta(days=days - 1 - d)
        outage = rng.random() < 0.10          # يومٌ يسقطُ فيه برجٌ ساعاتٍ قليلة
        for p in profiles:
            if written >= cap:
                stopped_at_cap = True
                break
            if rng.random() > p.activity:
                continue
            n = max(0, int(rng.gauss(p.sessions_per_day, p.sessions_per_day * 0.45) + 0.5))
            if outage:
                n = int(n * 0.25)
            for _ in range(n):
                start = draw_start(rng, day, p)
                minutes = max(0.5, rng.lognormvariate(0, 0.7) * p.avg_minutes)
                seq += 1
                buf.append(session_row(stamp, seq, p, start, minutes, rng))
                if rng.random() < p.reconnect_rate:
                    # انقطاعُ منتصفِ الجلسة: بطاقةٌ تُغلَقُ وأخرى تُفتَحُ في الثانيةِ نفسِها
                    seq += 1
                    buf.append(session_row(stamp, seq, p,
                                           start + dt.timedelta(seconds=int(minutes * 60)),
                                           max(0.5, rng.lognormvariate(0, 0.5) * p.avg_minutes), rng))
                if len(buf) >= batch:
                    flush()
        if anomalies and not stopped_at_cap:
            injected = (
                ("spike", 3, 120.0),
                ("stale", 1, 60.0 * 24 * 34),
                ("flap", 90, 0.7),
                ("ghost", 6, 30.0),
            )
            base = dt.datetime.combine(day, dt.time(21, 15))
            for kind, n_rows, minutes in injected:
                p = profiles[min({"spike": 0, "stale": 1, "flap": 2, "ghost": 3}[kind], len(profiles) - 1)]
                for k in range(n_rows):
                    seq += 1
                    if kind == "spike":
                        row = list(session_row(stamp, seq, p, base + dt.timedelta(minutes=3 * k),
                                               minutes, rng, tag="spike-"))
                        row[COL_BYTES_IN] = int(row[COL_BYTES_IN] * 9.0)
                        row[COL_BYTES_OUT] = int(row[COL_BYTES_OUT] * 9.0)
                        buf.append(tuple(row))
                    elif kind == "stale":
                        buf.append(session_row(stamp, seq, p, base - dt.timedelta(days=34), minutes,
                                               rng, open_row=True, tag="stale-"))
                    elif kind == "flap":
                        buf.append(session_row(stamp, seq, p, base + dt.timedelta(seconds=20 * k),
                                               minutes, rng, tag="flap-"))
                    else:
                        row = list(session_row(stamp, seq, p, base + dt.timedelta(minutes=7 * k),
                                               minutes, rng, tag="ghost-"))
                        # اسمٌ لا بطاقةَ له في clients: مسارُ ClientId=0 في التلخيصِ مقصودٌ
                        row[COL_USERNAME] = f"synth-ghost-{k}"
                        buf.append(tuple(row))
                    counters[kind] += 1
                if len(buf) >= batch:
                    flush()
        if stopped_at_cap:
            break

    # جلساتٌ مفتوحةٌ الآن: بلا هذا لا تُرى لوحةُ «مَن متصلٌ» بشيءٍ تقرأُه.
    for p in profiles[: max(1, len(profiles) // 8)]:
        seq += 1
        counters["open"] += 1
        buf.append(session_row(stamp, seq, p,
                               dt.datetime.now() - dt.timedelta(minutes=rng.randrange(5, 400)),
                               9999.0, rng, open_row=True))
    flush()
    return written, counters, stopped_at_cap


def check_stamp(stamp: str) -> str:
    """الختمُ يدخلُ في LIKE وفي أسماءِ الجلساتِ: لا مجالَ لأنماطِ حذفٍ خاطئة."""
    if not STAMP_RE.match(stamp or ""):
        raise GuardError("الختمُ يحتاجُ حروفاً وأرقاماً و_ فقط، بطولِ 24 فأقل (الوارد «%s»)" % stamp)
    return stamp


def purge(conn, stamp: str) -> int:
    check_stamp(stamp)
    like = f"SYNTH-{stamp}%"
    with conn.cursor() as cur:
        cur.execute("SELECT COUNT(*) AS c FROM radacct WHERE acctsessionid LIKE %s", (like,))
        before = int((cur.fetchone() or {}).get("c") or 0)
        cur.execute("DELETE FROM radacct WHERE acctsessionid LIKE %s", (like,))
    conn.commit()
    return before


def report_rows(conn) -> dict:
    with conn.cursor() as cur:
        cur.execute("""SELECT COUNT(*) AS sessions,
                              MIN(acctstarttime) AS first_at, MAX(acctstarttime) AS last_at,
                              SUM(acctstoptime IS NULL) AS open_rows,
                              COUNT(DISTINCT username) AS users,
                              SUM(acctsessionid LIKE 'SYNTH-%') AS synth_rows
                       FROM radacct""")
        return dict(cur.fetchone() or {})


def resolve(args) -> tuple[str, str, int, str, str]:
    """الإحداثياتُ من الأعلامِ ثم البيئةِ وحدها — لا سرَّ في سطرِ الأوامر."""
    database = args.database or os.environ.get("DB_NAME") or ""
    if not database:
        raise GuardError("لا --database ولا DB_NAME في البيئة — لا نكتبُ في «أقربِ قاعدة»")
    host = args.host or os.environ.get("DB_HOST") or "127.0.0.1"
    port = str(args.port or os.environ.get("DB_PORT") or os.environ.get("SYNTH_DB_PORT") or "3306")
    user = args.user or os.environ.get("DB_USER") or "root"
    password = os.environ.get("SYNTH_DB_PASSWORD") or os.environ.get("DB_PASSWORD") or os.environ.get("MYSQL_PWD") or ""
    return database, host, port, user, password


def connect(args) -> "pymysql.connections.Connection":
    database, host, port, user, password = resolve(args)
    conn = pymysql.connect(host=host, port=int(port), user=user, password=password,
                           database=database, charset="utf8mb4",
                           cursorclass=pymysql.cursors.DictCursor, autocommit=False,
                           connect_timeout=10)
    with conn.cursor() as cur:
        cur.execute("SELECT DATABASE() AS db")
        live = (cur.fetchone() or {}).get("db") or ""
    guard_database(database, live, args.allow_any_database, args.confirm or "",
                   extra_protected=env_database_names())
    # قاعدةٌ رَميٌّ باسمٍ صحيحٍ لكن بلا مخططٍ خطأٌ يقع فوراً، وانهيارُ pymysql رسالةٌ
    # إنجليزيةٌ عن جدولٍ مفقود بينما العلاجُ ملفٌ موجودٌ في المستودع.
    with conn.cursor() as cur:
        has_radacct = table_exists(cur, "radacct")
    if not has_radacct:
        conn.close()
        raise GuardError(
            f"لا جدولَ radacct في «{live}» — طبّق أولًا radius/database/radius_schema.sql "
            "أو infra/mysql/03-radius-schema.sh على هذه القاعدة ثم أعدِ المحاولة")
    print(f"[synth] الكتابةُ في «{live}» على «{host}:{port}» كمستخدمٍ «{user}» — لا سرَّ يُطبع", flush=True)
    return conn


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="مولّدُ radacct محاكاةً لقاعدةٍ رَميٍّ فقط (#123)")
    ap.add_argument("--database", help="اسمُ القاعدةِ الهدفِ؛ وإلا DB_NAME من البيئة")
    ap.add_argument("--host", help="وإلا DB_HOST (الافتراضي 127.0.0.1)")
    ap.add_argument("--port", help="وإلا DB_PORT (الافتراضي 3306)")
    ap.add_argument("--user", help="وإلا DB_USER (الافتراضي root)")
    ap.add_argument("--days", type=int, default=30, help="كم يوماً من التاريخِ تُبنى (الافتراضي 30)")
    ap.add_argument("--users", type=int, default=40, help="كم بصمةَ مشتركٍ (الافتراضي 40)")
    ap.add_argument("--end-day", help="آخرُ يومٍ YYYY-MM-DD — الافتراضي أمس، فاليومُ ناقصٌ بحكمِ التعريف")
    ap.add_argument("--stamp", help="ختمُ السطورِ (الافتراضي: وقتُ التشغيل)")
    ap.add_argument("--seed", type=int, help="بذرةٌ عشوائيةٌ لإنتاجٍ حرفيٍّ قابلٍ للتكرار")
    ap.add_argument("--nas", default="10.50.0.1,10.50.0.2,10.50.0.3,10.50.0.4",
                    help="عناوينُ البروجِ؛ تُقرأُ من جدولِ nas إن كان غيرَ فاضي")
    ap.add_argument("--anomalies", action="store_true",
                    help="احقنْ أنماطَ spike/stale/flap/ghost لكاشفِ الشذوذِ (#124)")
    ap.add_argument("--max-rows", type=int, default=400_000, help="سقفُ الجلساتِ في هذا التشغيل")
    ap.add_argument("--batch", type=int, default=1000, help="كم سطراً في كلِّ رحلةِ إدراج")
    ap.add_argument("--purge", metavar="STAMP", help="احذفْ كلَّ ما يحملُ هذا الختمَ ثم انهِ")
    ap.add_argument("--report", action="store_true", help="قراءةٌ فقط: كم في الجدولِ ومداها")
    ap.add_argument("--allow-any-database", action="store_true",
                    help="تجاوزُ قالبِ اسمِ الرميِ — يحتاج --confirm مطابقاً")
    ap.add_argument("--confirm", help="اكتبِ الاسمَ مرّةً ثانيةً هنا لإثباتِ النيّة")
    args = ap.parse_args(argv)

    def say(msg: str) -> None:
        print(msg, file=sys.stderr, flush=True)

    try:
        conn = connect(args)
    except GuardError as exc:
        print(f"مرفوض: {exc}", file=sys.stderr)
        return 2
    except pymysql.Error as exc:
        print(f"مرفوض: الاتصالُ فشل — {exc}", file=sys.stderr)
        return 2

    try:
        if args.report:
            for k, v in report_rows(conn).items():
                print(f"{k}: {v}")
            return 0

        if args.purge:
            print(f"محو: {purge(conn, args.purge)} سطراً بختمِ {args.purge}")
            return 0

        stamp = check_stamp(args.stamp or dt.datetime.now().strftime("%y%m%d%H%M"))
        removed = purge(conn, stamp)
        if removed:
            say(f"محوتُ {removed} سطراً من تشغيلٍ سابقٍ بالختمِ نفسِه")

        nas_pool = [x.strip() for x in args.nas.split(",") if x.strip()]
        with conn.cursor() as cur:
            try:
                cur.execute("SELECT nasname FROM nas ORDER BY id LIMIT 12")
                found = [r["nasname"] for r in (cur.fetchall() or []) if r.get("nasname")]
                if found:
                    nas_pool = found
            except pymysql.Error:
                pass                            # لا nas بعدُ — قائمةُ --nas تكفي للتطوير

        seed = args.seed if args.seed is not None else int(hashlib.md5(stamp.encode()).hexdigest()[:8], 16)
        rng = random.Random(seed)
        end_day = (dt.date.fromisoformat(args.end_day) if args.end_day
                   else dt.date.today() - dt.timedelta(days=1))
        profiles = make_profiles(max(1, args.users), rng, nas_pool)
        cap = max(1000, min(args.max_rows, 2_000_000))

        say(f"[synth] {len(profiles)} بصمة × {args.days} يوماً ← حتى {cap} جلسة | "
            f"البذرةُ {seed} | الشذوذُ {'محقون' if args.anomalies else 'بلا حقن'}")
        written, counters, hit_cap = generate(conn, profiles, args.days, stamp, rng, end_day,
                                              args.anomalies, max(1, args.batch), cap, say)
        if hit_cap:
            say("بلغتَ السقفَ قبلَ نهايةِ النافذة — ارفع --max-rows إن أردتَ تاريخاً أطول")

        print(f"ختمُ هذا التشغيل: {stamp}")
        print(f"الجلساتُ المكتوبة: {written}")
        print("المحقون: " + " ".join(f"{k}={v}" for k, v in counters.items()))
        print(f"التنظيفُ لاحقاً: python analytics-service/synthetic.py --database <نفسُها> --purge {stamp}")
        return 0
    except GuardError as exc:
        print(f"مرفوض: {exc}", file=sys.stderr)
        return 2
    except KeyboardInterrupt:                       # نصفُ تاريخٍ أفضلُ من ضياعِ كلِّ كتابة
        conn.rollback()
        say("قُطعَ التشغيل — ما كُتِبَ قبلَ اللحظةِ الأخيرةٍ محفوظٌ في صفقاتِه")
        return 130
    finally:
        conn.close()


if __name__ == "__main__":  # pragma: no cover
    raise SystemExit(main())
