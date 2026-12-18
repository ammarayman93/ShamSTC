#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""بذرُ بياناتٍ اصطناعيةٍ عربيةٍ بالكامل عبرَ واجهاتِ الـ REST نفسها التي تستدعيها الصفحاتُ.

لا يلمسُ قاعدةً حيةً: يعملُ على صحنِ المتصفحِ المعزولِ (shamstc_browser_demo على 3316).
كلُّ نداءٍ يُسجَّلُ بحالته، والإخفاقُ لا يُسكِتُ الباقي — السجلُّ هو الدليلُ لا الرسالة.
"""
import json
import os
import sys
import urllib.error
import urllib.request
from datetime import date, datetime, timedelta

BASE = os.environ.get("PLATE_BASE", "http://localhost:5000")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CREDS = os.path.join(ROOT, "qa", "browser-plate-creds.txt")

today = date.today()
records = []
ids = {}


def load_password():
    for line in open(CREDS, encoding="utf-8").read().splitlines():
        if line.startswith("password\t"):
            return line.split("\t", 1)[1]
    raise SystemExit("لا كلمةَ مرورٍ في qa/browser-plate-creds.txt — شغّل التسجيلَ أولاً")


def api(method, path, body=None, token=None):
    headers = {}
    if token:
        headers["Authorization"] = "Bearer " + token
    data = json.dumps(body, ensure_ascii=False).encode("utf-8") if body is not None else None
    if body is not None:
        headers["Content-Type"] = "application/json"
    req = urllib.request.Request(BASE + path, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            return r.status, json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        text = e.read().decode("utf-8", "replace")
        try:
            return e.code, json.loads(text)
        except Exception:
            return e.code, {"message": text[:200]}
    except Exception as e:
        return 0, {"message": str(e)[:200]}


def rows(path):
    """قائمةُ صفوفٍ من نقطةِ قراءةٍ، تتحمّل shapes الثلاثة (قائمة/مغلّف/موثّق)."""
    st, resp = api("GET", path, None, TOKEN)
    if st != 200 or not isinstance(resp, dict):
        return []
    d = resp.get("data")
    if isinstance(d, list):
        return d
    if isinstance(d, dict):
        for k in ("items", "rows", "data", "list"):
            if isinstance(d.get(k), list):
                return d[k]
    return []


def do(label, method, path, body=None, save=None, expect=200, guard=None):
    st, resp = api(method, path, body, TOKEN)
    ok = st == expect
    msg = str(resp.get("message", ""))[:160] if isinstance(resp, dict) else str(resp)[:160]
    if not ok and guard and any(g in msg for g in guard):
        # الحارسُ عملَ كما يجب: البذرةُ قابلةٌ لإعادةِ التشغيلِ، والصفُّ موجودٌ أصلاً.
        ok = True
        msg = "مرفوضٌ بالحارسِ المتوقع: " + msg
    if isinstance(resp, dict):
        data = resp.get("data")
        if save and isinstance(data, dict) and data.get("id") is not None:
            ids[save] = data["id"]
        elif save and isinstance(data, list) and data and isinstance(data[0], dict) \
                and data[0].get("id") is not None:
            ids[save] = data[0]["id"]
    records.append({"label": label, "method": method, "path": path, "status": st,
                    "ok": ok, "message": msg,
                    "saved": (save if save and save in ids else None)})
    print(("+ " if ok else "! ") + f"{label:44} {method:5} {path:40} {st} {msg[:90]}")
    return resp if isinstance(resp, dict) else {"message": resp}


def ensure(label, path, match_field, match_value, create_path, body, save=None):
    """لا يُكررُ صفّاً موجوداً: البذرةُ قابلةٌ لإعادةِ التشغيلِ على نفس الصحنِ."""
    for r in rows(path):
        if isinstance(r, dict) and r.get(match_field) == match_value:
            ids[save or match_value] = r.get("id")
            records.append({"label": label, "method": "GET", "path": path, "status": 200,
                            "ok": True, "message": "موجودٌ مسبقاً — لم يُكرر", "saved": save})
            print("= " + f"{label:44} موجودٌ مسبقاً ({match_value})")
            return r
    return do(label, "POST", create_path, body, save=save)


def iso(d):
    return d.strftime("%Y-%m-%d")


def noid(d):
    """يحذف كل قيمة None: الحقول الصريحة int لا تقبل null، والغيابُ أسلمُ من null."""
    return {k: v for k, v in d.items() if v is not None}


# ==================== الدخول ====================
_, resp = api("POST", "/api/auth/login", {"username": "owner", "password": load_password()})
TOKEN = resp["data"]["token"]
print("login ok")

# ==================== المراكز ====================
ensure("branch damascus", "/api/branches", "code", "DMSC", "/api/branches",
       {"code": "DMSC", "name": "مركزُ دمشق", "city": "دمشق", "area": "المزة",
        "address": "دمشق، شارعُ التجريب", "phone": "0111110001", "manager": "مالكُ اللوحة",
        "isActive": True, "notes": "مركزٌ اصطناعيٌّ لصحنِ المتصفحِ"}, save="branchDamascus")
ensure("branch hs", "/api/branches", "code", "HOMS", "/api/branches",
       {"code": "HOMS", "name": "مركزُ حمص", "city": "حمص", "area": "الزهراء",
        "phone": "0311110002", "isActive": True, "notes": "مركزٌ اصطناعيٌّ ثانٍ للعزلِ"},
       save="branchHoms")

# ==================== الموظفون ====================
for uname, nm, role, branch, scope, pw in [
    ("staff.dmsc", "موظفُ دمشقَ التجريبي", "Employee", ids.get("branchDamascus"), "Assigned", "StaffPlate#2026"),
    ("acc.plate", "محاسبُ اللوحةِ التجريبية", "Accountant", ids.get("branchHoms"), "All", "AccPlate#2026"),
    ("staff.homs", "موظفُ حمصَ التجريبي", "Employee", ids.get("branchHoms"), "Assigned", "StaffHoms#2026"),
    # حسابُ العربةِ الاصطناعيةِ: كلمةُ مرورِ هذا الحسابِ ليست سرّاً — صحنٌ محليٌّ
    # مُلقًى بعدَ التحققِ، وبياناتُهُ اصطناعيةٌ لا مشتركَ حقيقيّاً فيه.
    ("browser.admin", "مديرُ العربةِ الاصطناعيةِ", "Admin", ids.get("branchDamascus"), "All", "BrowserPlate#2026"),
]:
    key = {"staff.dmsc": "userDmsc", "acc.plate": "userAcc", "staff.homs": "userHoms",
           "browser.admin": "userBrowser"}[uname]
    if key in ids:
        continue
    resp = ensure("user " + uname, "/api/users", "username", uname, "/api/users",
                  {"username": uname, "password": pw, "fullName": nm,
                   "phone": "099100000" + str(len(ids)), "email": uname + "@example.test",
                   "status": "Active", "role": role, "branchId": branch, "branchScope": scope},
                  save=key)

# ==================== الرفوف ====================
ensure("warehouse main", "/api/warehouses", "code", "MAIN", "/api/warehouses",
       {"code": "MAIN", "name": "المستودعُ الرئيسي", "notes": "رفٌّ اصطناعيٌّ للشركةِ كلِّها"},
       save="whMain")
ensure("warehouse damascus", "/api/warehouses", "code", "WH-DMSC", "/api/warehouses",
       {"code": "WH-DMSC", "name": "رفُّ مركزِ دمشق", "branchId": ids.get("branchDamascus"),
        "notes": "رفٌّ خاصٌّ بمركزٍ واحد"}, save="whDmsc")
ensure("warehouse hs", "/api/warehouses", "code", "WH-HOMS", "/api/warehouses",
       {"code": "WH-HOMS", "name": "رفُّ مركزِ حمص", "branchId": ids.get("branchHoms"),
        "notes": "رفٌّ لاختبارِ حجبِ المخزونِ بين المراكز"}, save="whHoms")

# ==================== الباقات ====================
ensure("plan quota", "/api/plans", "name", "باقةُ الحصةِ التجريبية", "/api/plans",
       {"name": "باقةُ الحصةِ التجريبية", "speed": "16Mb/s", "price": 320000, "durationDays": 30,
        "description": "باقةٌ اصطناعيةٌ بحصةِ بياناتٍ", "isActive": True, "sortOrder": 9,
        "quotaGB": 60}, save="planQuota")
PLAN = ids.get("planQuota")

# ==================== أسعار الصرف قبل أي فاتيرةٍ بعملةٍ أجنبيةٍ ====================
do("exchange rate usd", "POST", "/api/accounting/exchange-rates",
   {"currency": "USD", "rate": 14500, "date": iso(today), "source": "سعرٌ اصطناعيٌّ"})

# ==================== الصناديق والعهدة ====================
boxes = rows("/api/cash-boxes")
print("cash boxes found:", len(boxes))
# عهدةٌ تصلح للتسوية: لها حاملٌ ولها مركزٌ معاً (PUT الصندوق لا ينقل مركزه عمداً)
custody = next((b for b in boxes if b.get("custodianUserId") and b.get("branchId")), None)
if boxes:
    ids["boxAny"] = boxes[0]["id"]
ensure("company main box", "/api/cash-boxes", "code", "SYN-MAIN", "/api/cash-boxes",
       {"code": "SYN-MAIN", "name": "صندوقُ الشركةِ الرئيسي", "currency": "SYP",
        "openingBalance": 10000000, "branchId": ids.get("branchDamascus"), "isMain": True,
        "notes": "صندوقٌ رئيسيٌّ اصطناعيٌّ للتسوياتِ"}, save="boxMain")
if custody:
    ids["boxCustody"] = custody["id"]
    do("fund custody box", "POST", "/api/cash-boxes/movement",
       {"cashBoxId": ids["boxCustody"], "direction": "In", "amount": 40000000,
        "notes": "تعزيزُ رصيدِ العهدةِ للتحققِ"})
else:
    ids["boxCustody"] = ids.get("boxMain")
# صندوقُ مركزٍ لا حاملَ له ولا رئيسيٌّ: التصفيةُ المباشرةُ على العهدةِ ممنوعةٌ عمداً
# (مرحلتان)، ووجهّةُ التحصيلِ هي الصندوقُ الرئيسي — فالمنطلقُ يجبُ أن يكون غيره.
center = next((b for b in boxes if b.get("branchId") and not b.get("custodianUserId")
               and not b.get("isMain") and b.get("isActive")
               and b.get("id") != ids.get("boxMain")), None)
if center:
    ids["boxCenter"] = center["id"]
else:
    # بلا إنشاءٍ صريحٍ يبقى ids["boxCenter"] غائباً فتُتخطّى «تصفيةُ صندوقِ المركزِ»
    # بصمتٍ، ويصيرُ الأخضرُ في السجلِ تغطيةً زائفةً لعقدٍ مالٍ مستقلٍّ عن تسليمِ العهدةِ.
    ensure("center box", "/api/cash-boxes", "code", "SYN-CENTER", "/api/cash-boxes",
           {"code": "SYN-CENTER", "name": "صندوقُ مركزٍ اصطناعيٌّ", "currency": "SYP",
            "openingBalance": 5000000, "branchId": ids.get("branchDamascus"),
            "notes": "منطلقُ التصفيةِ المباشرةِ"}, save="boxCenter")
if ids.get("boxCenter"):
    do("fund center box", "POST", "/api/cash-boxes/movement",
       {"cashBoxId": ids["boxCenter"], "direction": "In", "amount": 3000000,
        "notes": "تعزيزُ رصيدِ صندوقِ المركزِ"})
# فاتورةُ الشراءِ تُخصمُ من عهدةِ الحاجزِ نفسه لا من صندوقِ المركزِ: فالتعزيزُ هنا
# شرطٌ لمرورِ المسارِ، لا التفافٌ على الحارسِ — الحارسُ جرّبناهُ برفضِه الصريحِ أعلاه.
owner_id = next((u["id"] for u in rows("/api/users?limit=200")
                 if u.get("username") == "owner"), None)
if owner_id:
    ids["ownerId"] = owner_id
    for b in boxes:
        if b.get("custodianUserId") == owner_id and b.get("isActive"):
            do(f"fund actor box {b['id']}", "POST", "/api/cash-boxes/movement",
               {"cashBoxId": b["id"], "direction": "In", "amount": 40000000,
                "notes": "تعزيزُ عهدةِ المنفّذِ للتحققِ من مسارِ الشراءِ"})

# إصلاحُ أثرٍ خلّفه تشغيلٌ سابق: PUT الصندوق استبدالٌ كامل، فندُّ الحقل يعني قيمةً افتراضية.
for b in boxes:
    if b.get("id") == 10 and not b.get("isActive"):
        do("reactivate box 10", "PUT", "/api/cash-boxes/10",
           {"name": b.get("name"), "accountId": b.get("accountId"), "isActive": True,
            "custodianUserId": 1, "isMain": bool(b.get("isMain"))})

# ==================== العملاء ====================
clients = []
seed_clients = [
    ("أحمدُ الفارس", "0993000101", "دمشق، المزة، شارعُ 22", "دمشق", "branchDamascus"),
    ("سعادُ الحلبي", "0993000102", "دمشق، جرمانا، طريقُ المطار", "دمشق", "branchDamascus"),
    ("خالدُ النعسان", "0993000103", "حمص، الزهراء، كتلةُ 5", "حمص", "branchHoms"),
    ("ليناُ القاسم", "0993000104", "حمص، الوعر، شارعُ الرئيسية", "حمص", "branchHoms"),
    ("ياسرُ العلي", "0993000105", "دمشق، ركنُ الدين، شارعُ العلي", "دمشق", "branchDamascus"),
    ("هدىُ الشامي", "0993000106", "حمص، الدرمح، كتلةُ 12", "حمص", "branchHoms"),
]
existing = {c.get("fullName") for c in rows("/api/clients?limit=200")}
for i, (name, phone, addr, city, bkey) in enumerate(seed_clients, start=1):
    if name in existing:
        cid = next(c["id"] for c in rows("/api/clients?limit=200") if c.get("fullName") == name)
        clients.append({"id": cid, "name": name})
        records.append({"label": f"client {i}", "method": "GET", "path": "/api/clients",
                        "status": 200, "ok": True, "message": "موجودٌ مسبقاً", "saved": None})
        continue
    resp = do(f"client {i}", "POST", "/api/clients", noid({
        "nationalId": f"99{i:09d}", "fullName": name,
        "phone": phone, "email": f"client{i}@example.test",
        "address": addr, "city": city,
        "macAddress": f"02:00:00:00:{i:02d}:01", "ipAddress": f"10.77.21.{100+i}",
        "contractNumber": f"CR-{2026000+i}", "notes": "بطاقةٌ اصطناعيةٌ لصحنِ التحققِ",
        "idFrontImage": f"synthetic/id-front-{i}.jpg",
        "idBackImage": f"synthetic/id-back-{i}.jpg",
        "contractFrontImage": f"synthetic/contract-{i}.jpg",
        "isActive": True, "planId": PLAN, "paymentMethod": "cash",
        "branchId": ids.get(bkey), "receiveType": "Dish", "dishIp": f"10.77.9.{20+i}"}))
    d = resp.get("data")
    # استجابة إنشاء العميل تُرجع {"client": {"id": …}}، لا {"id": …} — والقراءةُ من
    # /api/clients هي المرجع إن غاب_Id من الردّ.
    cid = None
    if isinstance(d, dict):
        cid = (d.get("client") or {}).get("id") if isinstance(d.get("client"), dict) else d.get("id")
    if cid is None:
        found = [c for c in rows("/api/clients?limit=200") if c.get("fullName") == name]
        cid = found[0]["id"] if found else None
    clients.append({"id": cid, "name": name})
clients = [c for c in clients if c["id"]]
print("clients usable:", len(clients))

# ==================== الاشتراكات والفواتير والتحصيل ====================
# إنشاءُ العميل يُفعّل الاشتراك تلقائياً (خطة + 30 يوماً) بفاتورةٍ صفريةٍ مدفوعة،
# فالاشتراكُ هنا تحقّقٌ من مسار التجديد لا من التفعيل.
have_subs = {s.get("clientId"): s for s in rows("/api/subscriptions?pageSize=100")}
subs = []
for c in [x for x in clients if x.get("id")]:
    if c["id"] in have_subs:
        subs.append((c, have_subs[c["id"]]["id"]))
        continue
    resp = do(f"subscription c{c['id']}", "POST", "/api/subscriptions",
              noid({"userId": c["id"], "planId": PLAN, "days": 30,
                    "cashBoxId": ids.get("boxCustody")}))
    d = resp.get("data")
    if isinstance(d, dict) and d.get("id"):
        subs.append((c, d["id"]))
print("subs usable:", len(subs))

# فاتورةٌ يدويةٌ غيرُ مدفوعةٍ لكل اشتراكٍ، ثم سدادُها — هذا هو المسارُ الماليُّ
# الذي تُفتح من أجله الصفحاتُ (فواتيرُ ← دفعةٌ ← صندوقٌ ← دفترُ يوميةٍ).
manual_invoices = []
for c, sid in subs[:5]:
    resp = do(f"manual invoice c{c['id']}", "POST", "/api/invoices",
              {"clientId": c["id"], "subscriptionId": sid, "total": 320000,
               "dueDate": iso(today + timedelta(days=7))})
    d = resp.get("data")
    if isinstance(d, dict) and d.get("id"):
        manual_invoices.append(d)
print("unpaid invoices created:", len(manual_invoices))

for inv in manual_invoices:
    do(f"pay invoice {inv['id']}", "POST", "/api/payments", noid({
        "clientId": inv.get("clientId"), "amount": inv.get("total") or 320000,
        "invoiceId": inv.get("id"), "subscriptionId": inv.get("subscriptionId"),
        "paymentMethod": "cash", "referenceNumber": f"PY-{inv.get('id')}",
        "notes": "سدادٌ اصطناعيٌّ للتحققِ", "cashBoxId": ids.get("boxCustody")}))

# ==================== المصروفات ====================
for i, (cat, reason, amount) in enumerate([
    ("إيجار", "إيجارُ المركزِ لهذا الشهر", 150000),
    ("كهرباء", "فاتورةُ كهرباءِ البرجِ", 42000),
    ("صيانة", "تبديلُ كابلٍ مقطوع", 25000),
], start=1):
    do(f"expense {i}", "POST", "/api/expenses", noid({
        "amount": amount, "category": cat, "reason": reason,
        "notes": "صرفٌ اصطناعيٌّ", "cashBoxId": ids.get("boxCustody"),
        "branchId": ids.get("branchDamascus")}))

# ==================== المخزون ====================
mats = []
want_mats = [
    ("موجّهٌ لاسلكي", "قطعة", 40.0, 65.0, 20),
    ("كابلُ شبكةٍ CAT6", "متر", 0.8, 1.5, 300),
    ("مِقرِنٌ جداري", "قطعة", 12.0, 20.0, 40),
    ("مُبدّلُ منافذ", "قطعة", 55.0, 80.0, 12),
    ("مزوّدُ طاقة", "قطعة", 9.0, 15.0, 25),
]
have_mats = {m.get("name"): m["id"] for m in rows("/api/materials?limit=200")}
for i, (nm, unit, cost, sell, qty) in enumerate(want_mats, start=1):
    if nm in have_mats:
        mats.append(have_mats[nm])
        continue
    resp = do(f"material {i}", "POST", "/api/materials", {
        "name": nm, "unit": unit, "category": "تجهيزات", "code": f"SYN-{i:03d}",
        "costPrice": cost, "sellPrice": sell, "priceCurrency": "USD",
        "quantity": 0, "minStockAlert": 3, "description": "بطاقةٌ اصطناعيةٌ",
        "isActive": True, "warehouseId": ids.get("whMain")})
    d = resp.get("data")
    if isinstance(d, dict) and d.get("id"):
        mats.append(d["id"])
print("materials usable:", len(mats))

for idx, qty in enumerate([20, 300, 40, 12, 25]):
    if idx < len(mats) and ids.get("whMain"):
        do(f"stock receipt {idx+1}", "POST", "/api/stock/movement", {
            "productId": mats[idx], "warehouseId": ids["whMain"], "direction": "In",
            "quantity": qty, "notes": "إدخالٌ افتتاحيٌّ اصطناعيٌّ"})

if mats and ids.get("whDmsc"):
    do("stock transfer", "POST", "/api/stock/transfer",
       {"fromWarehouseId": ids["whMain"], "toWarehouseId": ids["whDmsc"],
        "items": [{"productId": mats[0], "quantity": 5}],
        "notes": "نقلٌ بين الرفوفِ للتحققِ"})
    transfers = rows("/api/stock/transfers?limit=5")
    if transfers:
        do("stock undo transfer", "POST", f"/api/stock/transfers/{transfers[0]['id']}/undo", None)

if mats:
    do("purchase invoice", "POST", "/api/purchase-invoices", noid({
        "supplierName": "موردٌ اصطناعيٌّ", "supplierPhone": "0991110000",
        "date": iso(today), "paymentStatus": "Paid", "paidAmount": 800.0, "currency": "USD",
        "warehouseId": ids.get("whMain"),
        "branchId": ids.get("branchDamascus"), "notes": "فاتورةُ شراءٍ اصطناعيةٌ",
        "items": [{"productId": m, "quantity": 10, "unitCost": 40.0} for m in mats[:2]]}),
       save="purchaseInvoice")
    do("sales invoice", "POST", "/api/sales-invoices", noid({
        "clientId": clients[0]["id"] if clients else None, "clientName": "زبونٌ نقديٌّ",
        "date": iso(today), "paymentStatus": "Paid", "paidAmount": 260.0, "currency": "USD",
        "warehouseId": ids.get("whMain"),
        "branchId": ids.get("branchDamascus"), "notes": "فاتورةُ بيعٍ اصطناعيةٌ",
        "items": [{"productId": m, "quantity": 2, "unitPrice": 65.0} for m in mats[:3]]}),
       save="salesInvoice")
    do("sale", "POST", "/api/sales/sell", noid({
        "productId": mats[0], "quantity": 1, "unitSellPrice": 65.0,
        "clientId": clients[1]["id"] if len(clients) > 1 else None,
        "clientName": "مشتركٌ تجريبي", "warehouseId": ids.get("whMain"),
        "notes": "بيعٌ نقديٌّ سريع"}))
    do("purchase", "POST", "/api/purchases", noid({
        "productId": mats[1], "productName": "كابلُ شبكةٍ CAT6", "quantity": 50,
        "costPerUnit": 0.8, "supplier": "موردٌ اصطناعيٌّ", "invoiceNumber": "SYN-PO-1",
        "warehouseId": ids.get("whMain"), "updateProductCostPrice": False,
        "notes": "مشتريٌّ مفردٌ اصطناعيٌّ"}))
    ensure("quotation", "/api/quotations", "clientName", "عرضُ سعرٍ تجريبي", "/api/quotations",
           noid({"clientId": clients[2]["id"] if len(clients) > 2 else None,
                 "clientName": "عرضُ سعرٍ تجريبي", "date": iso(today),
                 "validUntil": iso(today + timedelta(days=15)), "notes": "عرضٌ اصطناعيٌّ",
                 "items": [{"productId": m, "quantity": 3, "unitPrice": 65.0}
                           for m in mats[:2]]}), save="quotation")
    do("stock reconcile apply", "POST", "/api/stock/reconcile", None)

# ==================== الأبراج والشبكة ====================
ensure("tower 1", "/api/network/towers", "code", "TRW-D01", "/api/network/towers",
       {"name": "برجُ دمشقَ التجريبي", "code": "TRW-D01", "region": "ريفُ دمشق",
        "location": "تلٌّ شمالي", "latitude": 33.5138, "longitude": 36.2765, "isActive": True,
        "notes": "برجٌ اصطناعيٌّ"}, save="tower1")
ensure("tower 2", "/api/network/towers", "code", "TRW-H01", "/api/network/towers",
       {"name": "برجُ حمصَ التجريبي", "code": "TRW-H01", "region": "ريفُ حمص",
        "location": "طريقُ حماة", "latitude": 34.7268, "longitude": 36.7234, "isActive": True,
        "notes": "برجٌ اصطناعيٌّ ثانٍ"}, save="tower2")
ensure("distribution point", "/api/network/distribution-points", "name", "توزيعةُ المزةِ",
       "/api/network/distribution-points",
       noid({"name": "توزيعةُ المزةِ", "towerSiteId": ids.get("tower1"), "region": "المزة",
             "boxCount": 8, "isActive": True, "notes": "توزيعةٌ اصطناعيةٌ"}), save="distPoint")
ensure("router", "/api/network/routers", "name", "راوترُ التوزيعةِ", "/api/network/routers",
       noid({"name": "راوترُ التوزيعةِ", "towerSiteId": ids.get("tower1"),
             "nasIdentifier": "syn-nas-1", "managementIp": "10.77.9.1", "vpnIp": "10.77.9.1",
             "notes": "راوترٌ اصطناعيٌّ بلا بطاقةِ MikroTik"}), save="router")
ensure("access point", "/api/network/access-points", "name", "موجّهُ الحيِّ",
       "/api/network/access-points",
       noid({"name": "موجّهُ الحيِّ", "towerSiteId": ids.get("tower1"), "model": "SYN-AP-1",
             "ssid": "ShamTestAP", "managementIp": "10.77.9.11",
             "notes": "نقطةُ وصولٍ اصطناعيةٌ"}), save="ap")
cpe_have = {c.get("serialNumber") for c in rows("/api/network/cpes")}
if "CPE0001" in cpe_have:
    print("= cpe موجودٌ مسبقاً")
else:
    do("cpe", "POST", "/api/network/cpes", noid({
        "clientId": clients[0]["id"] if clients else None,
        "accessPointId": ids.get("ap"), "model": "SYN-CPE-1", "serialNumber": "CPE0001",
        "macAddress": "02:00:00:AA:BB:01", "managementIp": "10.77.9.101",
        "installedAt": iso(today - timedelta(days=20)), "notes": "مستقبِلٌ اصطناعيٌّ"}),
       save="cpe")
ensure("ptp link", "/api/network/ptp-links", "name", "وصلةُ دمشقَ حمص", "/api/network/ptp-links",
       noid({"name": "وصلةُ دمشقَ حمص", "fromTowerSiteId": ids.get("tower1"),
             "toTowerSiteId": ids.get("tower2"), "band": "5GHz", "frequency": "5745",
             "channelWidth": "40", "modulation": "64QAM", "distanceKm": 18.4,
             "capacityMbps": 300, "linkRole": "Backbone", "status": "active",
             "isBackup": False, "notes": "وصلةٌ نقطيةٌ اصطناعيةٌ"}), save="ptp")

# ==================== بطاقاتُ الراديو ====================
radios_have = {r.get("serialNumber") for r in rows("/api/radios")}
if "RAD0001" not in radios_have:
    do("radio card 1", "POST", "/api/radios", noid({
        "name": "بطاقةُ البرجِ الأولى", "vendor": "Ubiquiti", "role": "access-point",
        "kind": "ptp", "model": "SYN-5AC", "serialNumber": "RAD0001",
        "macAddress": "02:00:00:CC:00:01", "managementIp": "10.77.9.21", "port": 80,
        "useTls": False, "username": "synadmin", "password": "syn-pass", "radioName": "wt0",
        "towerSiteId": ids.get("tower1"), "lifecycle": "Approved",
        "notes": "بطاقةٌ اصطناعيةٌ لا تُقرأُ من هواءٍ حقيقي"}), save="radio1")
else:
    do("radio card 1 skip", "GET", "/api/radios", None, save="radio1")
if "RAD0002" not in radios_have:
    do("radio card 2", "POST", "/api/radios", noid({
        "name": "بطاقةُ البرجِ الثانية", "vendor": "mikrotik", "role": "station",
        "kind": "cpe", "model": "SYN-962", "serialNumber": "RAD0002",
        "macAddress": "02:00:00:CC:00:02", "managementIp": "10.77.9.22", "port": 80,
        "useTls": False, "username": "synadmin", "password": "syn-pass",
        "towerSiteId": ids.get("tower2"), "lifecycle": "Pending",
        "notes": "بطاقةٌ ثانيةٌ لصفحةِ الأسطولِ"}), save="radio2")

ensure("radio alert rule", "/api/radios/alert-rules", "name", "انخفاضُ الإشارةِ",
       "/api/radios/alert-rules", {
           "name": "انخفاضُ الإشارةِ", "metric": "signal", "operator": "<", "threshold": -85,
           "consecutiveSamples": 3, "severity": "warning", "vendorScope": "", "kindScope": "",
           "enabled": True, "description": "قاعدةٌ اصطناعيةٌ للتنبيهاتِ"})
do("radio firmware capability", "POST", "/api/radios/firmware/capabilities", {
    "vendor": "airOS", "model": "SYN-5AC", "firmwareVersion": "8.7.2",
    "features": {"settingsRead": "yes", "settingsWrite": "no"},
    "recommended": True, "baselineVersion": "8.7.0", "evidence": "قياسٌ اصطناعيٌّ"})
ensure("radio template", "/api/radios/templates", "name", "قالبُ الاختبارِ",
       "/api/radios/templates", {
           "name": "قالبُ الاختبارِ", "description": "قالبٌ اصطناعيٌّ", "loginPath": "/login",
           "loginBody": "username=${user}&password=${pass}", "readPath": "/cfg",
           "writeVerb": "POST", "writePath": "/set", "writeBody": "data=${json}",
           "enablePath": "", "disablePath": "", "fieldMap": "{}", "isActive": True},
       save="radioTemplate")
if ids.get("radio1"):
    do("radio impact simulate", "POST", "/api/radios/impact/simulate",
       {"deviceIds": [ids["radio1"]]})

# ==================== العناوين والموزعون ====================
ensure("ip pool", "/api/ipam/pools", "name", "مجمعُ دمشقَ التجريبي", "/api/ipam/pools",
       noid({"name": "مجمعُ دمشقَ التجريبي", "subnet": "10.77.21.0/24",
             "gateway": "10.77.21.1", "dns1": "8.8.8.8", "dns2": "1.1.1.1", "vlanId": 21,
             "poolType": "pppoe", "towerSiteId": ids.get("tower1"),
             "notes": "مجمعٌ اصطناعيٌّ"}), save="ipPool")
if clients and ids.get("ipPool"):
    do("ip assign", "POST", "/api/ipam/assign", {
        "ipPoolId": ids["ipPool"], "clientId": clients[0]["id"], "address": "10.77.21.150",
        "macAddress": "02:00:00:00:01:01", "purpose": "تجربةُ حجزٍ"},
       guard=["مخصص مسبقاً", "محجوز"])
ensure("reseller", "/api/resellers", "name", "موزعُ اللوحةِ", "/api/resellers",
       noid({"name": "موزعُ اللوحةِ", "companyName": "شركةُ التوزيعِ التجريبية",
             "phone": "0994000100", "email": "reseller@example.test",
             "commissionPercent": 12.5, "isActive": True, "userId": ids.get("userHoms"),
             "notes": "موزعٌ اصطناعيٌّ"}), save="reseller")
if "reseller" in ids:
    do("reseller topup", "POST", f"/api/resellers/{ids['reseller']}/topup",
       {"amount": 500000, "notes": "إيداعٌ اصطناعيٌّ"})
    do("reseller deduct", "POST", f"/api/resellers/{ids['reseller']}/deduct",
       {"amount": 75000, "notes": "سحبٌ اصطناعيٌّ"})

# ==================== التذاكر وطلبات العملاء ====================
tickets_have = {t.get("title") for t in rows("/api/tickets?limit=50")}
for i, (title, cat, prio) in enumerate([
    ("انقطاعُ الإنترنت", "outage", "high"),
    ("بطءُ السرعةِ", "slow", "medium"),
    ("طلبُ تركيبٍ", "installation", "low"),
], start=1):
    if title in tickets_have:
        continue
    resp = do(f"ticket {i}", "POST", "/api/tickets", noid({
        "clientId": clients[i]["id"] if len(clients) > i else None,
        "title": title, "description": f"وصفٌ اصطناعيٌّ للتذكرةِ {i}",
        "priority": prio, "category": cat}), save=f"ticket{i}")
if "ticket1" in ids:
    do("ticket reply", "POST", f"/api/tickets/{ids['ticket1']}/reply",
       {"message": "تمتْ المعاينةُ ميدانيّاً، بانتظارُ قطعةِ الغيارِ"})
    do("ticket status", "PUT", f"/api/tickets/{ids['ticket1']}/status", {"status": "InProgress"})
ensure("installation request", "/api/client-requests/installations", "address",
       "دمشق، ركنُ الدين، طلبٌ تجريبي", "/api/client-requests/installations",
       noid({"contactName": "صاحبُ الطلبِ", "phone": "0993000109",
             "address": "دمشق، ركنُ الدين، طلبٌ تجريبي",
             "preferredDate": iso(today + timedelta(days=3)),
             "description": "طلبُ تركيبٍ اصطناعيٌّ",
             "clientId": clients[0]["id"] if clients else None,
             "assignedTo": ids.get("userDmsc"),
             "scheduledDate": iso(today + timedelta(days=4))}), save="installation")

# ==================== الموارد البشرية ====================
ensure("department ops", "/api/hr/departments", "name", "قسمُ التشغيلِ",
       "/api/hr/departments",
       noid({"name": "قسمُ التشغيلِ", "code": "OPS", "branchId": ids.get("branchDamascus"),
             "managerName": "مالكُ اللوحة", "description": "قسمٌ اصطناعيٌّ",
             "isActive": True}), save="dept")
ensure("shift morning", "/api/hr/shifts", "name", "دوامُ الصباحِ", "/api/hr/shifts",
       {"name": "دوامُ الصباحِ", "startTime": "08:00", "endTime": "16:00", "graceMinutes": 15,
        "workDays": "1111100", "isActive": True}, save="shift")
emp_have = {e.get("fullName") for e in rows("/api/hr/employees?limit=100")}
emp_ids = []
for i, (nm, job, salary) in enumerate([
    ("موظفُ الاستقبالِ", "موظفُ خدمة", 400000),
    ("فنيُّ الميدانِ", "فنيُّ تركيب", 500000),
    ("محاسبُ المركزِ", "محاسب", 600000),
], start=1):
    if nm in emp_have:
        emp_ids.append(next(e["id"] for e in rows("/api/hr/employees?limit=100")
                            if e.get("fullName") == nm))
        continue
    resp = do(f"employee {i}", "POST", "/api/hr/employees", noid({
        "fullName": nm, "nationalId": f"88{i:09d}", "phone": f"0995000{i:03d}",
        "jobTitle": job, "departmentId": ids.get("dept"), "annualLeaveDays": 21,
        "hireDate": iso(today - timedelta(days=400 * i)), "baseSalary": salary,
        "salaryCurrency": "SYP", "shiftId": ids.get("shift"), "status": "Active",
        "fingerprintPin": f"{100+i}", "notes": "سجلٌّ اصطناعيٌّ"}))
    d = resp.get("data")
    if isinstance(d, dict) and d.get("id"):
        emp_ids.append(d["id"])
print("employees usable:", len(emp_ids))
for i, eid in enumerate(emp_ids, start=1):
    do(f"attendance {i}", "POST", "/api/hr/attendance", {
        "employeeId": eid, "date": iso(today - timedelta(days=i)),
        "checkIn": f"08:0{i}:00", "checkOut": f"16:1{i}:00",
        "status": "Present", "overtimeMinutes": 30 * i, "notes": "بصمةٌ اصطناعيةٌ"})
if emp_ids:
    ensure("leave request", "/api/hr/leaves", "reason", "سفرٌ اصطناعيٌّ", "/api/hr/leaves",
           {"employeeId": emp_ids[0], "type": "Annual",
            "startDate": iso(today + timedelta(days=5)),
            "endDate": iso(today + timedelta(days=9)), "reason": "سفرٌ اصطناعيٌّ"},
           save="leave")
    do("payroll adjustment", "POST", "/api/hr/payroll/adjustments", {
        "employeeId": emp_ids[1] if len(emp_ids) > 1 else emp_ids[0], "type": "Addition",
        "category": "Bonus", "amount": 50000, "reason": "مكافأةٌ اصطناعيةٌ", "date": iso(today)})
    do("payroll generate", "POST", "/api/hr/payroll/generate",
       {"deductForAbsence": True, "deductForLate": True, "payOvertime": True,
        "overtimeMultiplier": 1.5, "year": today.year, "month": today.month})
ensure("fingerprint device", "/api/hr/devices", "serialNumber", "ZK0001", "/api/hr/devices",
       {"name": "بصامةُ المكتبِ", "location": "الطابقُ الأرضي", "model": "SYN-ZK",
        "protocol": "Pull", "ipAddress": "10.77.9.201", "port": 80,
        "apiUsername": "synuser", "apiPassword": "synpass", "serialNumber": "ZK0001",
        "isActive": True}, save="hrDevice")

# ==================== المحاسبة ====================
acc_list = rows("/api/accounts?limit=300")
print("accounts found:", len(acc_list))
postable = [a for a in acc_list if a.get("isPostable") and a.get("code")]
cash_acc = next((a for a in postable if (a.get("type") or "").lower().startswith("asset")),
                postable[0] if postable else None)
rev_acc = next((a for a in postable if (a.get("type") or "").lower().startswith("revenue")),
               cash_acc)
if cash_acc and rev_acc:
    jv_have = [j for j in rows("/api/accounting/journal-entries?pageSize=200")
               if str(j.get("referenceNumber") or "").startswith("JV-SYN")]
    if jv_have:
        records.append({"label": "journal entry", "method": "GET",
                        "path": "/api/accounting/journal-entries", "status": 200, "ok": True,
                        "message": "قيدٌ اصطناعيٌّ موجودٌ — التكرارُ ممنوعٌ بالحارسِ", "saved": None})
        print("= journal entry                                  مرجعٌ موجودٌ مسبقاً")
    else:
        do("journal entry", "POST", "/api/accounting/journal-entries", {
            "description": "قيدٌ اصطناعيٌّ للتحققِ", "date": iso(today),
            "referenceNumber": f"JV-SYN-{datetime.now().strftime('%H%M%S')}",
            "debits": {cash_acc["code"]: 100000}, "credits": {rev_acc["code"]: 100000}})
    do("fixed asset", "POST", "/api/accounting/fixed-assets", {
        "name": "مولّدٌ كهربائيٌّ تجريبي", "purchaseCost": 1200000,
        "purchaseDate": iso(today - timedelta(days=200)), "depreciationRate": 20,
        "payFromAccountCode": cash_acc["code"]})
    do("cash box entry", "POST", "/api/accounting/cash-box-entries", {
        "accountCode": cash_acc["code"], "currency": "USD", "direction": "In",
        "foreignAmount": 100, "exchangeRate": 14500, "counterAccountCode": rev_acc["code"],
        "source": "manual", "reference": "SYN-CB-1", "notes": "قبضٌ اصطناعيٌّ بعملةٍ أجنبيةٍ"})
ensure("supplier", "/api/accounting/suppliers", "name", "موردٌ اصطناعيٌّ",
       "/api/accounting/suppliers", {"name": "موردٌ اصطناعيٌّ", "phone": "0991110000",
                                     "balance": 0}, save="supplier")
do("opening balances", "POST", "/api/accounting/opening-balances", None)
do("recalculate balances", "POST", "/api/accounting/recalculate-balances", None)

# ==================== التسويات والعهد ====================
if ids.get("boxCustody"):
    do("custody advance", "POST", "/api/settlements/advance",
       {"cashBoxId": ids["boxCustody"], "amount": 100000,
        "notes": "سلفةُ عهدةٍ اصطناعيةٌ"})
    already = [s for s in rows("/api/settlements?pageSize=100")
               if s.get("fromCashBoxId") == ids["boxCustody"]
               and (s.get("status") or "").lower() in ("pending", "requested", "بانتظار")]
    if already:
        ids["handover"] = already[0]["id"]
        records.append({"label": "handover request", "method": "GET", "path": "/api/settlements",
                        "status": 200, "ok": True, "message": "طلبٌ معلّقٌ موجودٌ", "saved": "handover"})
        print("= handover request                               طلبٌ معلّقٌ موجودٌ")
    else:
        do("handover request", "POST", "/api/settlements/request",
           {"cashBoxId": ids["boxCustody"], "notes": "طلبُ تسليمِ عهدةٍ اصطناعيٌّ"},
           save="handover")
if ids.get("boxCenter"):
    do("settle center box", "POST", "/api/settlements",
       noid({"fromCashBoxId": ids["boxCenter"], "toCashBoxId": ids.get("boxMain"),
             "full": False, "amount": 1500000, "kind": "Branch",
             "branchId": ids.get("branchDamascus"), "method": "Cash",
             "notes": "تصفيةُ صندوقِ مركزٍ اصطناعيٍّ"}))

# ==================== قراءاتُ التحقق ====================
for name, path in [("dashboard", "/api/dashboard"), ("ops today", "/api/ops/today"),
                   ("tasks board", "/api/tasks/board"), ("messaging", "/api/messaging"),
                   ("audit", "/api/audit?limit=5"), ("auth log", "/api/audit/auth?limit=5"),
                   ("radius sessions", "/api/radius/sessions"),
                   ("schema status", "/api/schema/status")]:
    do("read " + name, "GET", path, None)

summary = {
    "at": datetime.now().isoformat(timespec="seconds"),
    "total": len(records),
    "ok": sum(1 for x in records if x["ok"]),
    "failed": [x for x in records if not x["ok"]],
    "ids": ids,
}
# خطوةٌ لم تَجْرٍ أسوأ من خطوةٍ فشلت: الفشلُ يُرى، والتخطّي يُخضرِجُ السجلَ بكذبٍ.
REQUIRED = ["branchDamascus", "branchHoms", "planQuota", "boxMain", "boxCustody", "boxCenter",
            "handover", "purchaseInvoice", "salesInvoice", "quotation", "tower1", "tower2",
            "ptp", "radio1", "ipPool", "reseller", "installation", "dept", "leave",
            "hrDevice", "supplier", "userBrowser"]
summary["missing_ids"] = [k for k in REQUIRED if not ids.get(k)]
out = os.path.join(ROOT, "qa", "logs", "browser-seed-summary.json")
os.makedirs(os.path.dirname(out), exist_ok=True)
json.dump(summary, open(out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print(f"\nTOTAL={summary['total']} OK={summary['ok']} FAILED={summary['total']-summary['ok']} "
      f"MISSING={len(summary['missing_ids'])} {' '.join(summary['missing_ids'])}")
print("summary -> qa/logs/browser-seed-summary.json")
sys.exit(0 if not summary["failed"] and not summary["missing_ids"] else 1)
