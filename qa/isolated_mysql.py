"""Isolated MySQL instance for the ShamSTC test suite.

start  -> initialises a throwaway datadir under this folder and serves 127.0.0.1 only
stop   -> shuts that instance down
status -> reports the recorded pid/port
"""
import json
import os
import socket
import subprocess
import sys
import time

BASE = os.path.dirname(os.path.abspath(__file__))
MYSQL_BIN = r"C:\Program Files\MySQL\MySQL Server 8.0\bin"
DEFAULT_PORT = 3316
STATE = os.path.join(BASE, "instance.json")


def free_port(port):
    with socket.socket() as s:
        s.bind(("127.0.0.1", port))


def base_args(datadir):
    return [
        os.path.join(MYSQL_BIN, "mysqld.exe"),
        "--no-defaults",
        "--basedir=" + MYSQL_BIN.replace("\\", "/").rsplit("/bin", 1)[0],
        "--datadir=" + datadir,
    ]


def start(port):
    if os.path.exists(STATE):
        print(json.dumps({"started": False, "reason": "instance.json exists; run stop first"}))
        return 1
    datadir = os.path.join(BASE, "datadir-%d" % port)
    try:
        free_port(port)
    except OSError:
        print(json.dumps({"started": False, "reason": "port %d already in use" % port}))
        return 1

    initialised = os.path.isfile(os.path.join(datadir, "ibdata1"))
    if not initialised:
        os.makedirs(datadir, exist_ok=True)
        init_log = os.path.join(BASE, "initialize.err")
        rc = subprocess.run(
            base_args(datadir) + ["--initialize-insecure", "--log-error=" + init_log],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        )
        if rc.returncode != 0:
            print(json.dumps({"started": False, "reason": "initialize failed", "log": init_log}))
            return 1

    run_log = os.path.join(BASE, "mysqld.err")
    flags = subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP
    proc = subprocess.Popen(
        base_args(datadir) + [
            "--bind-address=127.0.0.1",
            "--port=%d" % port,
            "--mysqlx=0",
            # أربعون صفيحةً تُنشئ كلُّها قاعدةً بمئةِ جدولٍ في وقتٍ واحد: بالسقفِ
            # الافتراضي (100M redo، 256M pool، fsync لكل معاملةٍ، binlogٌ حيّ)
            # تجوعُ redo فيقفُ كلُّ DDLٍ عندَ مهلةِ الموصلِ وتُقرأُ النتيجةُ failuresَ
            # لا وجودَ لها. هذه معدّلاتٌ لبيئةِ اختبارٍ تُرمى بعدَها، لا للإنتاج.
            "--innodb-redo-log-capacity=1G",
            "--innodb-buffer-pool-size=1G",
            "--innodb-flush-log-at-trx-commit=0",
            "--innodb-flush-method=unbuffered",
            "--skip-log-bin",
            "--max-connections=400",
            "--table-definition-cache=4096",
            "--open-files-limit=8192",
            "--log-error=" + run_log,
            "--pid-file=" + os.path.join(BASE, "mysqld.pid"),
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
        print(json.dumps({"started": False, "reason": "server never accepted a socket", "log": run_log}))
        return 1

    json.dump({"pid": proc.pid, "port": port, "host": "127.0.0.1", "datadir": datadir},
              open(STATE, "w", encoding="utf-8"))
    print(json.dumps({"started": True, "pid": proc.pid, "port": port, "datadir": datadir}))
    return 0


def mysqlcli(port, sql_file):
    return [
        os.path.join(MYSQL_BIN, "mysql.exe"),
        "--no-defaults", "--protocol=TCP", "--host=127.0.0.1", "--port=%d" % port,
        "--user=root", "-e", sql_file,
    ]


def stop():
    if not os.path.exists(STATE):
        print(json.dumps({"stopped": False, "reason": "no instance.json"}))
        return 1
    st = json.load(open(STATE, encoding="utf-8"))
    subprocess.run(
        [os.path.join(MYSQL_BIN, "mysqladmin.exe"), "--no-defaults", "--protocol=TCP",
         "--host=127.0.0.1", "--port=%d" % st["port"], "--user=root", "shutdown"],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )
    deadline = time.time() + 40
    while time.time() < deadline:
        try:
            with socket.create_connection(("127.0.0.1", st["port"]), timeout=1):
                time.sleep(0.5)
        except OSError:
            break
    os.remove(STATE)
    print(json.dumps({"stopped": True, "pid": st["pid"], "port": st["port"],
                      "datadir_kept": st["datadir"]}))
    return 0


def status():
    if not os.path.exists(STATE):
        print(json.dumps({"running": False}))
        return 1
    st = json.load(open(STATE, encoding="utf-8"))
    try:
        with socket.create_connection(("127.0.0.1", st["port"]), timeout=1):
            st["reachable"] = True
    except OSError:
        st["reachable"] = False
    print(json.dumps(st))
    return 0 if st["reachable"] else 1


if __name__ == "__main__":
    cmd = sys.argv[1] if len(sys.argv) > 1 else "status"
    port = int(sys.argv[2]) if len(sys.argv) > 2 else DEFAULT_PORT
    sys.exit({"start": lambda: start(port), "stop": stop, "status": status}.get(cmd, status)())
