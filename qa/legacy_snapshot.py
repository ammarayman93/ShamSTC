#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""بانيُ لقطةِ المخططِ القديمةِ للاختبارِ المتخطَّى أصلاً.

الفكرةُ: قاعدةٌ رميةٌ باسمٍ مبدوءٍ بـ shamstc_ على الخادمِ المعزولِ (127.0.0.1) تُبنى من
تفريغِ مخططٍ فقط (--no-data) لقاعدةِ تطويرٍ قديمةِ الشكل، ثم تُملأ صفوفٌ اصطناعيةٌ لا
حقيقيةً فيها. بعدَ ذلك يعملُ اختبارُ RestoredLegacyDatabaseUpgradePreservesEveryOldColumnAndReadsOldSecrets
على هيئةٍ قريبةٍ من نسخةِ إنتاجٍ مستعادة: 93 جدولاً وأعمدةٌ ناقصة، لا بياناتِ مشتركين.

الأمرُ لا يلمسُ أيَّ خادمٍ خارجَ الحلقةِ المغلقة، ولا يقرأ صفاً واحداً من المصدر.
وفوقَ الحلقةِ برهانُ ملكيةٍ: لا CREATE ولا DROP قبلَ أن تُرى علامةُ isolated_mysql.py
(shamstc_qa_owner_…) حيّةً داخلَ الخادمِ نفسِه، فحلقةٌ مغلقةٌ واحدةٌ لا تمنعُ شجرةَ
عملٍ من كتابةِ لقطةٍ على قاعدةِ شجرةٍ أخرى — وهذا هو ثقبُ #423 بعينِه.
"""

import os
import re
import subprocess
import sys

SNAP_DB = "shamstc_legacy_snap"
SEED_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "legacy-seed.sql")
LOOPBACK = ("127.0.0.1", "localhost", "::1")

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")


def parse(conn):
    """يُحوّلُ نصَّ الاتصالِ إلى قاموسٍ صغيرٍ بلا فقدانِ أيِّ قيمةٍ إلى خارجِ الطرفية."""
    parts = {}
    for chunk in (conn or "").split(";"):
        if "=" not in chunk:
            continue
        key, value = chunk.split("=", 1)
        parts[key.strip().lower()] = value.strip()
    return parts


def require_loopback(conn, label):
    p = parse(conn)
    host = p.get("server", "")
    if host not in LOOPBACK:
        sys.exit(f"مرفوضٌ: {label} تشيرُ إلى مضيفٍ غيرِ حلقيّ «{host}».")
    return p


OWNER_RE = re.compile(r"^shamstc_qa_owner_[0-9a-f]{8,32}$")


def admin_conn(conn):
    p = parse(conn)
    return "Server=%s;Port=%s;Uid=%s;Pwd=%s" % (
        p.get("server", ""), p.get("port", "3306"), p.get("uid", "root"), p.get("pwd", ""))


def require_owned(conn, label):
    """الحاجزُ الثاني بعدَ الحلقةِ المغلقةِ: لا تُنشَأُ قاعدةٌ ولا تُسقَطُ على خادمٍ لم
    تُثبَتْ ملكيتُهُ حيّاً. علامةُ qa/ (shamstc_qa_owner_…) يكتبُها isolated_mysql.py داخلَ
    الخادمِ، فرؤيتُها هناك برهانٌ من الفمِ لا من الورقةِ — بدونِهِ تكفي حلقةٌ مغلقةٌ واحدةٌ
    لتكتبَ شجرةُ عملٍ على قاعدةِ شجرةٍ أخرى، وهو عينُ ما صنعتَهُ #423.
    """
    marker = (os.environ.get("SHAMSTC_QA_OWNER_DB") or "").strip()
    if not marker:
        sys.exit(f"مرفوضٌ: {label} بلا SHAMSTC_QA_OWNER_DB — qa/run-tests.sh لا يُصدِّرُ"
                 " سلسلةَ اتصالٍ قبلَ برهانِ الملكيةِ، فمَنْ ضبطَ هذهِ البيئةَ لم يمرَّ"
                 " بالبوابةِ.")
    if not OWNER_RE.match(marker):
        sys.exit(f"مرفوضٌ: علامةُ الملكيةِ «{marker}» ليستْ على شكلِ shamstc_qa_owner_<hex>.")
    if not scalar(conn, f"SHOW DATABASES LIKE '{marker}'"):
        p = parse(conn)
        sys.exit(f"مرفوضٌ: الخادمُ الحيُّ على {p['server']}:{p.get('port', '3306')} لا يحملُ"
                 f" علامةَ الملكيةِ {marker}: هذهِ سلسلةُ اتصالٍ بخادمٍ غيرِ خادمِ البرهانِ.")
    return marker


def run(args, conn, stdin_file=None, capture=False):
    env = dict(os.environ)
    p = parse(conn)
    password = p.get("pwd", "")
    env["MYSQL_PWD"] = password
    argv = ["mysql", "--protocol=TCP", f"--host={p['server']}", f"--port={p.get('port', '3306')}",
            f"--user={p.get('uid', 'root')}", "--default-character-set=utf8mb4"]
    argv += args
    with (open(stdin_file, "rb") if stdin_file else open(os.devnull, "rb")) as handle:
        return subprocess.run(argv, stdin=handle, env=env, text=True, encoding="utf-8",
                              capture_output=capture)


def scalar(conn, sql):
    res = run(["-N", "-e", sql], conn, capture=True)
    return (res.stdout or "").strip()


def load_dump(source_conn):
    """يُفرّغُ المخططَ من قاعدةِ التطويرِ، وإن تعذّرَ الوصولُ إليها يرجعُ إلى التفريغِ
    المحفوظِ في المستودعِ — وإلّا صارَ الاختبارُ القديمُ تخطٍّ رماديّاً على آلةٍ لا فيها 3307.
    يعيدُ (نصَّ المخططِ، مصدرَ القراءةِ)."""
    src = require_loopback(source_conn, "مصدرُ المخططِ القديم")
    dump = subprocess.run(
        ["mysqldump", "--protocol=TCP", f"--host={src['server']}", f"--port={src.get('port', '3306')}",
         f"--user={src.get('uid', 'root')}", "--no-data", "--no-tablespaces", "--skip-triggers",
         "--skip-comments", "--routines=false", "--set-gtid-purged=OFF",
         "--default-character-set=utf8mb4", src.get("database", "")],
        env=dict(os.environ, MYSQL_PWD=src.get("pwd", "")), capture_output=True, text=True, encoding="utf-8")
    text = dump.stdout or ""
    if dump.returncode == 0 and text:
        return text, f"قاعدةُ التطويرِ {src['server']}:{src.get('port', '3306')}"
    cached = os.path.join(os.path.dirname(SEED_FILE), "legacy-schema-dump.sql")
    if os.path.isfile(cached) and os.path.getsize(cached) > 1024:
        with open(cached, encoding="utf-8") as handle:
            return handle.read(), f"التفريغُ المحفوظُ qa/{os.path.basename(cached)}"
    sys.exit("فشلَ تفريغُ المخطط ولا يوجدُ محفوظٌ: " + (dump.stderr or "").strip()[:400])


def build(source_conn, test_conn):
    tables_text, origin = load_dump(source_conn)
    require_loopback(test_conn, "الخادمُ المعزول")
    require_owned(test_conn, "لقطةُ المخططِ القديمِ")
    tables = re.findall(r"^CREATE TABLE `([a-zA-Z0-9_]+)`", tables_text, re.M)
    if "radiodevices" not in [t.lower() for t in tables]:
        sys.exit("المصدرُ لا يبدو قاعدةَ المشروع: جدولُ الراديو غائبٌ عن التفريغ.")

    admin = admin_conn(test_conn)
    drop(test_conn)
    if run(["-e", f"CREATE DATABASE `{SNAP_DB}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci"], admin).returncode:
        sys.exit("تعذّرَ إنشاءُ قاعدةِ اللقطة.")

    schema_path = os.path.join(os.path.dirname(SEED_FILE), "legacy-schema-dump.sql")
    if origin.startswith("قاعدةُ"):
        with open(schema_path, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(tables_text)
    if run([SNAP_DB], admin, stdin_file=schema_path).returncode:
        sys.exit("تعذّرَ تحميلُ المخططِ إلى اللقطة.")
    if run([SNAP_DB], admin, stdin_file=SEED_FILE).returncode:
        sys.exit("تعذّرَ تحميلُ الصفوفِ الاصطناعية.")

    seeded = [t for t in tables
              if (scalar(test_conn, f"SELECT COUNT(*) FROM `{SNAP_DB}`.`{t}`") or "0").isdigit()
              and int(scalar(test_conn, f"SELECT COUNT(*) FROM `{SNAP_DB}`.`{t}`") or "0") > 0]
    rows = sum(int(scalar(test_conn, f"SELECT COUNT(*) FROM `{SNAP_DB}`.`{t}`") or "0") for t in seeded)
    print(f"بنيتُ اللقطةَ {SNAP_DB} من {origin}: جداولُ={len(tables)} "
          f"معبّأةٌ اصطناعياً={len(seeded)} فارغةٌ={len(tables) - len(seeded)} صفوفٌ={rows}")
    print("التشغيل: "
          f'SHAMSTC_LEGACY_UPGRADE_MYSQL="Server={parse(test_conn)["server"]};'
          f'Port={parse(test_conn).get("port", "3306")};Uid=root;Pwd=;Database={SNAP_DB}"')
    return 0


def drop(conn):
    require_loopback(conn, "الخادمُ المعزول")
    require_owned(conn, "إسقاطُ اللقطةِ")
    admin = admin_conn(conn)
    run(["-e", f"DROP DATABASE IF EXISTS `{SNAP_DB}`"], admin)
    print(f"أسقطتُ اللقطةَ {SNAP_DB} إن كانت موجودة.")


def status(conn):
    require_loopback(conn, "الخادمُ المعزول")
    admin = admin_conn(conn)
    n = scalar(admin, f"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA='{SNAP_DB}'")
    lifecycle = scalar(admin,
                       f"SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='{SNAP_DB}'"
                       " AND TABLE_NAME='radiodevices' AND COLUMN_NAME='Lifecycle'")
    marker = (os.environ.get("SHAMSTC_QA_OWNER_DB") or "").strip()
    owned = bool(marker) and OWNER_RE.match(marker) and scalar(admin, f"SHOW DATABASES LIKE '{marker}'")
    print(f"لقطةٌ: جداولُ={n or 0} وعمودُ Lifecycle={'موجودٌ (مُرقّى)' if lifecycle == '1' else 'غائبٌ (قديم)'}"
          f" والملكيةُ={'مثبوتةٌ بالعلامةِ' if owned else 'غيرُ مثبوتةٍ — لا بناءَ ولا إسقاطَ'}")


def main():
    if len(sys.argv) < 2 or sys.argv[1] not in ("build", "drop", "status"):
        sys.exit("الاستخدام: python qa/legacy_snapshot.py {build|drop|status}")
    test_conn = os.environ.get("SHAMSTC_TEST_MYSQL")
    if not test_conn:
        sys.exit("Set SHAMSTC_TEST_MYSQL to the isolated loopback server (qa/run-tests.sh prints it).")
    if sys.argv[1] == "build":
        source_conn = os.environ.get("SHAMSTC_LEGACY_SOURCE_MYSQL",
                                     "Server=127.0.0.1;Port=3307;Uid=root;Pwd=;Database=isp_system")
        return build(source_conn, test_conn)
    if sys.argv[1] == "drop":
        return drop(test_conn) or 0
    return status(test_conn) or 0


if __name__ == "__main__":
    sys.exit(main())
