"""Isolated MySQL instance for the ShamSTC test suite.

start        -> يقيمُ خادماً رَمِيّاً بمجلدِ بياناتٍ تحتَ qa/ هذهِ الشجرةِ وحدَها
stop         -> يُطفئُ خادماً أُثبِتَ أنَّ هذهِ الشجرةَ تملِكُهُ، لا خادماً باسمِ منفذٍ
status       -> يطبعُ منافذَ هذهِ الشجرةِ المسجَّلةَ والمنفذَ المشتقَّ
port         -> يطبعُ المنفذَ الذي تخصّهُ هذهِ الشجرةُ (صريحٌ أو مشتقٌّ من بصمةِ المسارِ)
assert-owned -> يرفضُ أو يقبلُ: هل الخادمُ الحيُّ على هذا المنفذِ خادمُ هذهِ الشجرةِ حقّاً؟
owner-db     -> اسمُ قاعدةِ العلامةِ بعدَ إثباتِ الملكيةِ، ليُصدَّرَ إلى الاختباراتِ
claim        -> يكتبُ العلامةَ الحيّةَ على خادمٍ قائم (datadir هذهِ الشجرةِ، أو الصريحُ
                «external» لوعاءٍ رَمِيٍّ كما في CI)

الحاجزُ قيامٌ على حقيقةٍ من الخادمِ نفسِهِ لا على ورقةٍ محليةٍ: `@@port` و`@@datadir` حيّاً،
وقاعدةُ علامةٍ مكتوبةٌ داخلَهُ. لا `--force` هنا ولا متغيّرُ بيئةٍ يُرخي الحارسَ —
قرارُ المالكِ في 2026-12-29: ما لا تُثبَتُ ملكيتُهُ لا يُوقَفْ ولا يُكتَبْ عليهِ.
"""
import hashlib
import json
import os
import socket
import subprocess
import sys
import time
import uuid

BASE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(BASE)
MYSQL_BIN = r"C:\Program Files\MySQL\MySQL Server 8.0\bin"


def client(tool):
    """عميلُ MySQL اسماً وموضعاً: على ويندوزَ يُثبَّتُ المسارُ المطلقُ أولاً لأنَّ PATH فيهِ
    قد يقودُ إلى نسخةٍ أقدمَ من نسخةِ الخادمِ، وعلى لينكسَ (بوابةُ CI) لا يوجدُ هذا المسارُ
    أصلاً فالعميلُ من PATH كما تُثبّتُهُ خطوةُ default-mysql-client. المسارُ الميّتُ المكتوبُ
    حرفياً كانَ يقتلُ الطبقةَ المستضافةَ في أقلَّ من ثانيةٍ بمردودِ 3: FileNotFoundError في
    server_facts تُترجَمُ إلى «لا خادمَ»، فلا علامةَ ولا TRX ولا اختبارٌ واحدٌ جرى — وهيَ
    علّةُ حمرةِ ci على لينكسَ من يومِ عزلِ MySQL (#423) لا علّةُ الشيفرةِ تحتَ الاختبارِ.»"""
    exe = tool + (".exe" if os.name == "nt" else "")
    pinned = os.path.join(MYSQL_BIN, exe)
    if os.path.isfile(pinned):
        return pinned
    if os.name == "nt":
        die({"reason": "لا %s تحتَ MYSQL_BIN" % exe, "tried": pinned}, code=3)
    return tool

LEGACY_STATE = os.path.join(BASE, "instance.json")
# النطاقُ 3340–3399 لا يزاحمُ المنفذينِ التاريخيينِ 3316 و3317، ولا يُفترَضُ فيهِ خادمٌ.
PORT_BASE, PORT_SPAN = 3340, 60

# العربيةُ في المخرجاتِ شرطٌ لا زينةٌ: الأسماءُ المرفوضةُ يجب أن تُقرَأَ في سجلِّ البوابةِ،
# وواجهةُ الطرفيةِ هنا cp720 — بلا هذا تتحوّلُ رسالةُ الرفضِ إلى UnicodeEncodeError.
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")


def norm(path):
    return (path or "").replace("\\", "/").rstrip("/").lower()


def unescape(path):
    """`mysql -B` يهرّبُ الشرطةَ المائلةَ: `C:\\Users` حرفياً. لو مرّتْ كما هيَ لتفرّقَ
    المسارُ عن مسارٍ ولرُفضَ خادمٌ يملِكُ هذا الفرعُ نفسَهُ — وهذا هو البرهانُ كلُّهُ."""
    return (path or "").replace("\\\\", "\\").replace("\t", " ").strip()


def sql_path(path):
    return norm(unescape(path))


def state_path(port):
    return os.path.join(BASE, "instance-%d.json" % port)


def token_path(port):
    return os.path.join(BASE, "owner-%d.token" % port)


def pidfile_path(port):
    return os.path.join(BASE, "mysqld-%d.pid" % port)


def datadir_of(port):
    return os.path.join(BASE, "datadir-%d" % port)


def derived_port():
    digest = hashlib.sha256(norm(ROOT).encode("utf-8")).hexdigest()
    return PORT_BASE + (int(digest[:8], 16) % PORT_SPAN)


def resolve_port(raw=None):
    text = (raw if raw is not None else os.environ.get("QA_MYSQL_PORT", "") or "").strip()
    if not text:
        return derived_port()
    if not text.isdigit() or not (1024 <= int(text) <= 65535):
        die({"reason": "منفذٌ غيرُ صحيحٍ", "value": text}, code=3)
    return int(text)


def die(payload, code=2):
    payload.setdefault("ok", False)
    print(json.dumps(payload, ensure_ascii=False))
    sys.exit(code)


def listener_pids(port):
    """الصنجاتُ التي تستمعُ فعلاً على هذا المنفذِ، لا ما تقوله ورقةُ الحالةِ."""
    try:
        out = subprocess.run(["netstat", "-ano", "-p", "tcp"], capture_output=True,
                             text=True, encoding="utf-8", errors="replace").stdout
    except OSError:
        return []
    pids = set()
    for line in out.splitlines():
        cols = line.split()
        # TCP  127.0.0.1:3316  0.0.0.0:0  LISTENING  66516  — الحالةُ عمودٌ 3 لا 2.
        if len(cols) >= 5 and cols[0].upper() == "TCP" and cols[3].upper() == "LISTENING":
            if cols[1] in ("127.0.0.1:%d" % port, "0.0.0.0:%d" % port, "[::1]:%d" % port):
                if cols[4].isdigit():
                    pids.add(int(cols[4]))
    return sorted(pids)


def base_args(datadir):
    exe = client("mysqld")
    args = [exe, "--no-defaults"]
    if exe.endswith("mysqld.exe"):
        # basedirُ قرصٍ مثبتٍ لا PATH: على لينكسَ يستنتجُ الخادمُ نفسَهُ، والقيمةُ الخاطئةُ
        # هنا تُفشلُ التهيئةَ لا تُبطئُها.
        args.append("--basedir=" + MYSQL_BIN.replace("\\", "/").rsplit("/bin", 1)[0])
    args.append("--datadir=" + datadir)
    return args


def mysqlcli(port, sql):
    return [
        client("mysql"),
        "--no-defaults", "--protocol=TCP", "--host=127.0.0.1", "--port=%d" % port,
        "--user=root", "-N", "-B", "-e", sql,
    ]


def server_facts(port):
    """`@@port, @@datadir, @@pid_file` من الخادمِ الحيِّ؛ None حينَ لا يجيبُ."""
    try:
        res = subprocess.run(mysqlcli(port, "SELECT @@port, @@datadir, @@pid_file"),
                             capture_output=True, text=True, encoding="utf-8", errors="replace")
    except OSError as ex:
        die({"reason": "لا clientَ MySQL: لا مثبتٌ ولا من PATH", "error": str(ex)}, code=3)
    if res.returncode != 0:
        return None
    lines = (res.stdout or "").strip().splitlines()
    if not lines:
        return None
    cols = lines[0].split("\t")
    if len(cols) < 2:
        return None
    try:
        answered = int(cols[0])
    except ValueError:
        return None
    return {"port": answered, "datadir": sql_path(cols[1]),
            "pid_file": sql_path(cols[2]) if len(cols) > 2 else ""}


def is_hex(token):
    return bool(token) and len(token) in (12, 16, 32) \
        and all(c in "0123456789abcdef" for c in token)


def read_token(port):
    path = token_path(port)
    if not os.path.isfile(path):
        return None
    token = open(path, encoding="utf-8").read().strip()
    return token if is_hex(token) else None


def owner_db_name(token):
    return "shamstc_qa_owner_%s" % token


def marker_present(port, owner_db):
    res = subprocess.run(mysqlcli(port, "SHOW DATABASES LIKE '%s'" % owner_db),
                         capture_output=True, text=True, encoding="utf-8", errors="replace")
    return res.returncode == 0 and bool((res.stdout or "").strip())


def datadir_is_ours(datadir):
    return datadir.startswith(norm(BASE) + "/")


def state_for(port):
    """الحالةُ المسجَّلةُ لهذا المنفذِ: ملفُّه أو الورقةُ القديمةُ الوحيدةُ إن سمّتهُ."""
    for path in (state_path(port), LEGACY_STATE):
        if not os.path.isfile(path):
            continue
        try:
            st = json.load(open(path, encoding="utf-8"))
        except (ValueError, OSError):
            continue
        if st.get("port") == port:
            return st
    return None


def prove(port):
    """قراءةٌ فقط: يعيدُ (ok, تفصيلاً) — لا يكتبُ ولا يُطفئُ ولا يحذفُ.

    الملكيةُ علامةٌ حيّةٌ داخلُ الخادمِ لا ورقةٌ محليّةٌ: قاعدةُ `shamstc_qa_owner_<token>`
    مكتوبةٌ من توكنٍ تملِكُ هذهِ الشجرةُ ملفَّهُ، و`@@port` يُطابقُ المنفذَ المسؤولَ عنهُ.
    `verdict` آلةٌ قابلةٌ للفرعِ (absent / refused / owned) لأنَّ مطابقةَ نصٍّ عربيٍّ
    برمجياً هي نفسُ علةِ #423 التي نُصلِحُها.
    """
    facts = server_facts(port)
    pids = listener_pids(port)
    if facts is None:
        if pids:
            return False, {"verdict": "refused", "owner_pids": pids,
                           "reason": "منفذُ %d مأخوذٌ بخادمٍ لا يجيبُ كجذرٍ بلا كلمةِ سرٍّ "
                                     "(أو ليس MySQL): لا مسَّ لهُ" % port}
        return False, {"verdict": "absent", "reason": "لا خادمَ يسمعُ على %d" % port}
    base = {"port": port, "server_datadir": facts["datadir"], "owner_pids": pids,
            "this_tree": norm(BASE)}
    if facts["port"] != port:
        base.update({"verdict": "refused",
                     "reason": "الخادمُ يردُّ بـ@@port=%d على منفذٍ سُئلَ عنهُ %d"
                               % (facts["port"], port)})
        return False, base
    token = read_token(port)
    if token:
        expected = owner_db_name(token)
        if not marker_present(port, expected):
            base.update({"verdict": "refused", "owner_db": expected,
                         "reason": "قاعدةُ العلامةِ %s غائبةٌ عن الخادمِ الحيِّ رغمَ وجودِ "
                                   "التوكنِ: علامةٌ حُذفتْ أو خادمٌ استُبدِلَ" % expected})
            return False, base
        st = state_for(port)
        if st and st.get("owner_db") and st["owner_db"] != expected:
            base.update({"verdict": "refused", "owner_db": expected,
                         "reason": "ورقةُ الحالةِ تُسمّي «%s» وهو لا يطابقُ التوكنَ"
                                   % st["owner_db"]})
            return False, base
        base.update({"verdict": "owned", "marker": "proven", "owner_db": expected,
                     "recorded_pid": (st or {}).get("pid"), "datadir": facts["datadir"]})
        return True, base
    if datadir_is_ours(facts["datadir"]):
        base.update({"verdict": "owned", "marker": "datadir-only",
                     "datadir": facts["datadir"],
                     "reason": "مجلدُ البياناتِ تحتَ qa/ هذهِ الشجرةِ ولا توكنَ بعدْ: "
                               "شغّلْ claim لتكتبَ العلامةَ"})
        return True, base
    base.update({"verdict": "refused",
                 "reason": "لا توكنَ هنا ولا علامةٌ على الخادمِ ومجلدُ بياناتِهِ ليس تحتَ "
                           "qa/ هذهِ الشجرةِ: خادمٌ لا تملِكُهُ هذهِ الشجرةُ فلا يمسَّ"
                           " ولا يُوقَفْ ولا تُكتَبْ عليهِ قاعدةُ اختبارٍ"})
    return False, base


def write_marker(port, token, state_extra):
    """يكتبُ البرهانَ نفسَهُ في المكانينِ (خادمٌ جديدٌ أو خادمٌ قائمٌ): توكنٌ + قاعدةُ علامةٍ
    حيّةٌ + ورقةُ حالةٍ. لا يُصدَّرُ اسمُ العلامةِ قبلَ أن تُرى في SHOW DATABASES."""
    db = owner_db_name(token)
    if subprocess.run(mysqlcli(port, "CREATE DATABASE IF NOT EXISTS `%s`" % db),
                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode != 0:
        die({"reason": "تعذّرَ إنشاءُ قاعدةِ العلامةِ", "owner_db": db}, code=2)
    if not marker_present(port, db):
        die({"reason": "العلامةُ لم تظهرْ في SHOW DATABASES بعدَ إنشاءِها", "owner_db": db},
            code=2)
    with open(token_path(port), "w", encoding="utf-8") as handle:
        handle.write(token + "\n")
    state = {"port": port, "host": "127.0.0.1", "owner_db": db, "worktree": ROOT}
    state.update(state_extra or {})
    with open(state_path(port), "w", encoding="utf-8") as handle:
        json.dump(state, handle, ensure_ascii=False)
    return db


def claim(port, mode=""):
    """يكتبُ علامةَ الملكيةِ الحيّةَ: توكنٌ هنا + قاعدةُ `shamstc_qa_owner_…` هناك.

   datadirُ هذهِ الشجرةِ يُطالَبُ ببرهينِ (توكنٌ أو `@@datadir` تحتَ qa/). أمّا خادمٌ خارجيٌّ
    فمجلدُ بياناتِهِ لا يراهُ من هنا، فلا تُقبلُ عليهِ علامةٌ إلّا بالصريحِ `external` — وهو
    تصريحُ المشغّلِ بأنَّ الخادمَ وعاءٌ رَمِيٌّ، لا إرخاءٌ للحارسِ: من بعدِ هذا يصيرُ كلُّ
    stopٍ وكتابةٍ محكومينَ بالعلامةِ نفسِها.
    """
    facts = server_facts(port)
    if facts is None:
        die({"reason": "لا خادمَ يجيبُ على %d فلا تُكتبُ علامةٌ" % port,
             "owner_pids": listener_pids(port)}, code=1)
    if facts["port"] != port:
        die({"reason": "الخادمُ يردُّ بـ@@port=%d على %d: لا علامةَ على منفذٍ مغايرٍ"
             % (facts["port"], port)}, code=2)
    if not datadir_is_ours(facts["datadir"]) and mode != "external":
        die({"reason": "مجلدُ بياناتِ %d ليس تحتَ هذهِ الشجرةِ: إن كانَ وعاءً رَمِيّاً "
                       "فامررِ الصريحَ «external»" % port,
             "server_datadir": facts["datadir"]}, code=2)
    token = read_token(port) or uuid.uuid4().hex[:16]
    db = write_marker(port, token, {
        "datadir": facts["datadir"], "claimed": True,
        "pid": (state_for(port) or {}).get("pid"),
    })
    ok, payload = prove(port)
    if not ok:
        die({"reason": "كُتبتِ العلامةُ ثم لم تُثبَتِ القراءةُ", "proof": payload}, code=3)
    print(json.dumps({"claimed": True, "port": port, "owner_db": db,
                      "external": mode == "external"}, ensure_ascii=False))
    return 0


def start(port):
    if os.path.exists(state_path(port)):
        die({"reason": "instance-%d.json موجودٌ: شغّلْ stop أولاً" % port}, code=2)
    if listener_pids(port):
        ok, payload = prove(port)
        if ok:
            payload["reused"] = True
            print(json.dumps(payload, ensure_ascii=False))
            return 0
        die({"reason": "المنفذُ %d مأخوذٌ بخادمٍ لا تملِكُهُ هذهِ الشجرةُ، فلا نزوحَ إلى سواهُ"
             % port, "proof": payload}, code=2)

    datadir = datadir_of(port)
    initialised = os.path.isfile(os.path.join(datadir, "ibdata1"))
    token = read_token(port)
    if initialised and not token:
        die({"reason": "datadir-%d فيهَ بياناتٌ ولا owner-%d.token يثبتُ أنَّ هذهِ الشجرةَ "
                       "أنشأتَهُ، فلا يُعادُ استعمالُهُ بصمتٍ" % (port, port)}, code=2)
    if not initialised:
        token = uuid.uuid4().hex[:16]
        os.makedirs(datadir, exist_ok=True)
        init_log = os.path.join(BASE, "initialize-%d.err" % port)
        if subprocess.run(base_args(datadir) + ["--initialize-insecure", "--log-error=" + init_log],
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode != 0:
            die({"reason": "initialize failed", "log": init_log}, code=3)

    run_log = os.path.join(BASE, "mysqld-%d.err" % port)
    flags = subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP
    proc = subprocess.Popen(
        base_args(datadir) + [
            "--bind-address=127.0.0.1",
            "--port=%d" % port,
            "--mysqlx=0",
            # أربعون صفيحةً تُنشئ كلُّها قاعدةً بمئةِ جدولٍ في وقتٍ واحدٍ: بالسقفِ
            # الافتراضيِّ (100M redo، 256M pool، fsync لكلِّ معاملةٍ، binlogٌ حيٌّ)
            # تجوعُ redo فيقفُ كلُّ DDLٍ عندَ مهلةِ الموصلِ وتُقرأُ النتيجةُ failuresَ
            # لا وجودَ لها. هذهِ معدّلاتٌ لبيئةِ اختبارٍ تُرمى بعدَها، لا للإنتاجِ.
            "--innodb-redo-log-capacity=1G",
            "--innodb-buffer-pool-size=1G",
            "--innodb-flush-log-at-trx-commit=0",
            "--innodb-flush-method=unbuffered",
            "--skip-log-bin",
            "--max-connections=400",
            "--table-definition-cache=4096",
            "--open-files-limit=8192",
            "--log-error=" + run_log,
            "--pid-file=" + pidfile_path(port),
        ],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=flags,
    )

    deadline = time.time() + 90
    while time.time() < deadline:
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=1):
                break
        except OSError:
            time.sleep(0.5)
    else:
        die({"reason": "الخادمُ لم يقبلْ اتصالاً", "log": run_log, "launcher_pid": proc.pid},
            code=3)

    ok, payload = prove(port)
    if not ok:
        die({"reason": "الملكيةُ لم تُثبَتْ بعدَ الإقامةِ، فلا تُصدَّرُ سلسلةُ اتصالٍ",
             "proof": payload, "launcher_pid": proc.pid}, code=2)
    pids = listener_pids(port)
    db = write_marker(port, token, {
        "datadir": datadir, "pid": pids[0] if pids else proc.pid, "launcher_pid": proc.pid,
    })
    print(json.dumps({"started": True, "owned": True, "port": port,
                      "pid": pids[0] if pids else proc.pid, "datadir": datadir,
                      "owner_db": db, "listener_pids": pids}, ensure_ascii=False))
    return 0


def assert_owned(port):
    ok, payload = prove(port)
    payload["owned"] = ok
    print(json.dumps(payload, ensure_ascii=False))
    if ok:
        return 0
    # 1 = لا شيءَ هنا فليُقَمْ؛ 2 = خادمٌ حيٌّ لا تملِكُهُ الشجرةُ فلا يُمْسَّ.
    # الفرعُ على verdict لا على نصٍّ عربيٍّ: مطابقتُنا السابقةُ للنصِّ هي علةُ #423.
    return 1 if payload.get("verdict") == "absent" else 2


def show_owner_db(port):
    ok, payload = prove(port)
    if not ok or payload.get("marker") != "proven":
        if ok:
            die({"reason": "الخادمُ قائمٌ على بياناتِ هذهِ الشجرةِ لكن لا علامةَ حيّةً "
                           "عليهِ: شغّلْ claim أولاً", "port": port}, code=2)
        return assert_owned(port)
    print(payload["owner_db"])
    return 0


def legacy_state_port():
    """المنفذُ الذي تُسمّيه الورقةُ القديمةُ، وإلّا None."""
    if not os.path.isfile(LEGACY_STATE):
        return None
    try:
        st = json.load(open(LEGACY_STATE, encoding="utf-8"))
    except (ValueError, OSError):
        return None
    return int(st["port"]) if st.get("port") else None


def stop(port):
    ok, payload = prove(port)
    if not ok:
        payload.update({"stopped": False, "state_kept": True})
        print(json.dumps(payload, ensure_ascii=False))
        return 2
    subprocess.run([os.path.join(MYSQL_BIN, "mysqladmin.exe"), "--no-defaults",
                    "--protocol=TCP", "--host=127.0.0.1", "--port=%d" % port,
                    "--user=root", "shutdown"],
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    deadline = time.time() + 40
    while time.time() < deadline:
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=1):
                time.sleep(0.5)
        except OSError:
            break
    still = listener_pids(port)
    if still:
        print(json.dumps({"stopped": False, "state_kept": True, "port": port,
                          "owner_pids": still,
                          "reason": "المنفذُ ما يزالُ يستمعُ بعدَ أمرِ الإطفاءِ: الحالةُ محفوظةٌ "
                                    "لأنَّ الإطفاءَ لم يقعْ"}, ensure_ascii=False))
        return 1
    removals = [state_path(port), token_path(port)]
    # الورقةُ القديمةُ قد تُسمّي منفذاً آخرَ (هكذا ضاعَ 3316 في #423): لا تُمْسَحْ عنها.
    if legacy_state_port() == port:
        removals.append(LEGACY_STATE)
    cleaned = []
    for path in removals:
        if os.path.isfile(path):
            os.remove(path)
            cleaned.append(os.path.basename(path))
    print(json.dumps({"stopped": True, "port": port, "datadir_kept": datadir_of(port),
                      "cleaned": cleaned}, ensure_ascii=False))
    return 0


def status(port=None):
    if port is None:
        found = []
        for name in os.listdir(BASE):
            if name.startswith("instance-") and name.endswith(".json"):
                try:
                    found.append(int(name[len("instance-"):-len(".json")]))
                except ValueError:
                    continue
        legacy = legacy_state_port()
        print(json.dumps({"instances": sorted(set(found + ([legacy] if legacy else []))),
                          "derived_port": derived_port(),
                          "legacy_state_port": legacy}))
        return 0
    ok, payload = prove(port)
    payload.update({"port": port, "running": bool(listener_pids(port)), "owned": ok})
    print(json.dumps(payload, ensure_ascii=False))
    return 0 if payload["running"] and ok else 1


COMMANDS = {"start": start, "stop": stop, "status": status, "assert-owned": assert_owned,
            "owner-db": show_owner_db, "claim": claim}


if __name__ == "__main__":
    cmd = sys.argv[1] if len(sys.argv) > 1 else "status"
    if cmd == "port":
        print(resolve_port(sys.argv[2] if len(sys.argv) > 2 else None))
        sys.exit(0)
    if cmd not in COMMANDS:
        die({"reason": "أمرٌ مجهولٌ", "cmd": cmd, "known": sorted(list(COMMANDS) + ["port"])},
            code=3)
    if cmd == "status" and len(sys.argv) < 3:
        sys.exit(status())
    port = resolve_port(sys.argv[2] if len(sys.argv) > 2 else None)
    if cmd == "claim":
        sys.exit(claim(port, (sys.argv[3] if len(sys.argv) > 3 else "").strip()))
    sys.exit(COMMANDS[cmd](port))
