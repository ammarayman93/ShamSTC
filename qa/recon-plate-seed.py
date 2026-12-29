"""Bakes a throwaway ShamTechPOS database and pushes it through the real
import door, so the reconciliation screen is verified against movements the
product itself wrote rather than hand-inserted rows.

Usage: python qa/recon-plate-seed.py            # build + preview + apply
"""
import json
import sqlite3
import sys
import urllib.error
import urllib.request

BASE = "http://localhost:5050/api"
DB_PATH = "qa/logs/local_pos_recon.db"
CREDS = "qa/browser-plate-creds.txt"

# الاسمُ والكميةُ فقط في الملف: الباركودُ والثمنُ يدخلانِ من شاشةِ البطاقةِ،
# والفروقاتُ المقصودةُ هنا سطرٌ ناقصٌ وسطرٌ زائدٌ وسطرٌ لا ثمنَ لهُ.
PRODUCTS = [
    # (Name, Barcode, PurchasePrice, SalePrice, StockQuantity, MinAlertLevel, Description)
    ("راوترُ شامِ تكِ المزدوجُ", "6290000011", 118.0, 185.0, 24, 4, "نسخةٌ مُوزَّعةٌ من دفاترِ المحاسبةِ"),
    ("مقصَّةُ أليافٍ بصريةٍ", "6290000012", 0.0, 60.0, 7, 2, "بلا ثمنِ شراءٍ في الدفترِ القديمِ"),
    ("سويتشُ ثمانيةِ منافذَ", "6290000013", 96.5, 140.0, 15, 3, ""),
    ("كيبلُ أليافٍ 20م", "6290000014", 12.25, 26.0, 60, 10, ""),
    ("منفذُ ONT جيجابت", "6290000015", 41.0, 72.0, 31, 6, ""),
]


def read_creds():
    creds = {}
    with open(CREDS, encoding="utf-8") as fh:
        for line in fh:
            key, _, value = line.partition("\t")
            if not value:
                key, _, value = key.partition("=")
            creds[key.strip()] = value.strip()
    return creds.get("user") or "owner", creds.get("password")


def build_sqlite():
    try:
        import os
        if os.path.exists(DB_PATH):
            os.remove(DB_PATH)
    except OSError:
        pass
    conn = sqlite3.connect(DB_PATH)
    conn.execute("""CREATE TABLE Products (
        Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Barcode TEXT,
        PurchasePrice REAL, SalePrice REAL, StockQuantity REAL,
        MinAlertLevel INTEGER, Description TEXT)""")
    conn.executemany(
        "INSERT INTO Products (Name, Barcode, PurchasePrice, SalePrice, StockQuantity, MinAlertLevel, Description)"
        " VALUES (?,?,?,?,?,?,?)", PRODUCTS)
    conn.execute("""CREATE TABLE ProductImages (Id INTEGER PRIMARY KEY, ProductId INTEGER, Data BLOB)""")
    conn.commit()
    n = conn.execute("SELECT count(*) FROM Products").fetchone()[0]
    conn.close()
    return n


def post_multipart(token, path, file_field, file_path, mime):
    boundary = "----shamstcReconPlateBoundary"
    with open(file_path, "rb") as fh:
        payload = fh.read()
    head = (
        f"--{boundary}\r\n"
        f'Content-Disposition: form-data; name="{file_field}"; filename="local_pos.db"\r\n'
        f"Content-Type: {mime}\r\n\r\n"
    ).encode()
    tail = f"\r\n--{boundary}--\r\n".encode()
    req = urllib.request.Request(BASE + path, data=head + payload + tail, method="POST")
    req.add_header("Content-Type", f"multipart/form-data; boundary={boundary}")
    req.add_header("Authorization", "Bearer " + token)
    return request(req)


def request(req):
    try:
        with urllib.request.urlopen(req, timeout=120) as resp:
            return resp.status, json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as exc:
        body = exc.read().decode("utf-8", "replace")
        try:
            body = json.loads(body)
        except ValueError:
            pass
        return exc.code, body


def login():
    user, password = read_creds()
    body = json.dumps({"username": user, "password": password}).encode()
    req = urllib.request.Request(BASE + "/auth/login", data=body, method="POST")
    req.add_header("Content-Type", "application/json")
    status, payload = request(req)
    if status != 200:
        # كلمةُ المرورِ لا تُطبَعُ: الرمزُ والشهادةُ يكفيانِ للتشخيصِ
        return None, (status, str(payload)[:300])
    data = payload.get("data") or {}
    return data.get("token"), (status, sorted(data.keys()))


def get(token, path):
    req = urllib.request.Request(BASE + path)
    req.add_header("Authorization", "Bearer " + token)
    return request(req)


def main():
    built = build_sqlite()
    print(f"sqlite_rows={built} file={DB_PATH}")

    token, note = login()
    print("login:", note[0], note[1])
    if not token:
        return 2

    status, preview = post_multipart(token, "/materials/pos-import?apply=false", "file", DB_PATH,
                                     "application/x-sqlite3")
    d = (preview or {}).get("data") or {}
    print("preview:", status, "willCreate=", d.get("willCreate"), "unpriced=", d.get("unpriced"),
          "hasImages=", d.get("hasImagesTable"), "msg=", (preview or {}).get("message"))

    status, applied = post_multipart(token, "/materials/pos-import?apply=true&updateMatched=false", "file",
                                     DB_PATH, "application/x-sqlite3")
    d = (applied or {}).get("data") or {}
    print("apply:", status, "created=", d.get("created"), "updated=", d.get("updated"),
          "images=", d.get("imagesWritten"), "applied=", d.get("applied"),
          "msg=", (applied or {}).get("message"))

    status, mats = get(token, "/materials?page=1&pageSize=50")
    md = (mats or {}).get("data") or {}
    rows = md.get("data") or []
    print("materials:", status, "total=", md.get("total"))
    for r in rows:
        print("  card", r.get("id"), r.get("code"), r.get("name"), "qty=", r.get("quantity"),
              "cost=", r.get("costPrice"), "conf=", r.get("costConfidence"))

    status, diff = get(token, "/stock/settlement/differences")
    dd = (diff or {}).get("data") or {}
    print("differences:", status, json.dumps({k: v for k, v in dd.items() if k != "rows"}, ensure_ascii=False))
    for r in (dd.get("rows") or [])[:12]:
        print("  line", json.dumps(r, ensure_ascii=False))
    return 0 if status == 200 else 1


if __name__ == "__main__":
    sys.exit(main())
