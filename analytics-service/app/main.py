"""خدمةُ التحليلات المصاحبة — قراءةٌ إحصائيةٌ من طبقةِ التلخيص، بلا كتابةٍ ولا بوابة.

لماذا بايثون إلى جانبِ ASP.NET؟ لأن الشغلَ هنا متّجهٌ لا قائمةُ أرقام: توزيعُ
الاستهلاك وقنواتُه وقياسُ التشتّت تُكتب في سطرَين بـ pandas/scikit-learn، وتُكتب
في طبقةِ تطبيقٍ واحدة بحسابٍ يدويٍّ يخطئ بصمت. أما القرارُ الأمني — من يرى ماذا —
فيبقى حيث هو في .NET، وهذه الخدمة تنفّذ ما يصلها من نطاقٍ ولا تخترعه.

الحدودُ كما هي مقصودة: توكنٌ داخلي إلزامي، لا CORS ولا جلسات، ومنفذٌ يُربَط على
127.0.0.1 أو على شبكةٍ داخلية فقط، وقاعدةُ بياناتٍ لا تُكتب ولا يمكن أن تُكتب.
"""
from __future__ import annotations

import datetime as dt
import hmac
import logging
from typing import Any

import pandas as pd
import pymysql
from fastapi import Depends, FastAPI, HTTPException, Query, Request
from fastapi.responses import JSONResponse

from . import anomaly, churn
from .config import VERSION, ConfigError, Settings
from .db import Database, ReadOnlyViolation
from .scope import Scope

SETTINGS_ENV = "ANALYTICS_SETTINGS"
log = logging.getLogger("shamstc.analytics")


def _err(status: int, message: str) -> JSONResponse:
    return JSONResponse(status_code=status, content={"ok": False, "message": message})


class State:
    """ما تُجهّزه الخدمةُ مرةً واحدة عند الإقلاع."""

    def __init__(self, settings: Settings) -> None:
        self.settings = settings
        self.db = Database(settings)
        self.started_at = dt.datetime.now(dt.timezone.utc)


def get_state(request: Request) -> State:
    state = getattr(request.app.state, "analytics", None)
    if state is None:
        raise HTTPException(status_code=503, detail="خدمةُ التحليلات لم تُقلَع بإعداداتٍ صحيحة")
    return state


def require_token(request: Request) -> State:
    """بوابةٌ واحدة: توكنٌ داخلي في ترويسةٍ أو في bearer.

    المقارنةُ بـ compare_digest لا بـ «==» لأن زمنَ المقارنة المبكّر يسرّب طولَ
    السرِّ لمن يقيس التجاوب. لا جلسةَ ولا كوكي هنا: المتصلُ الوحيد المفروض هو
    طبقةُ .NET، وهي تحمل السرَّ نفسه من البيئة.
    """
    state = get_state(request)
    supplied = request.headers.get("x-analytics-token") or ""
    if not supplied:
        auth = request.headers.get("authorization") or ""
        if auth.lower().startswith("bearer "):
            supplied = auth[7:].strip()
    if not hmac.compare_digest(supplied, state.settings.token):
        raise HTTPException(status_code=401, detail="توكنُ الخدمةِ الداخلية غيرُ مطابق")
    return state


def _parse_when(raw: str | None, end: bool = False) -> dt.datetime | None:
    if not raw:
        return None
    text = raw.strip().replace("Z", "").replace("T", " ")
    if len(text) == 10:
        d = dt.datetime.fromisoformat(text)
        return d + dt.timedelta(days=1) - dt.timedelta(seconds=1) if end else d
    return dt.datetime.fromisoformat(text)


def _window(request: Request, date_from: str | None, date_to: str | None,
            default_hours: int) -> tuple[dt.datetime, dt.datetime]:
    end = _parse_when(date_to) or dt.datetime.now()
    start = _parse_when(date_from) or end - dt.timedelta(hours=default_hours)
    if start >= end:
        raise HTTPException(status_code=400, detail="بدايةُ المدة يجب أن تسبق نهايتها")
    if (end - start) > dt.timedelta(days=366):
        raise HTTPException(status_code=400, detail="المدةُ أوسع من سنةٍ في طلبٍ واحد")
    return start, end


def _scope_of(request: Request, unrestricted: bool, branch_ids: str | None) -> Scope:
    try:
        return Scope.parse(unrestricted, branch_ids)
    except ValueError as exc:
        raise HTTPException(status_code=400, detail=str(exc)) from exc


app = FastAPI(title="ShamSTC Analytics", version=VERSION, docs_url=None, redoc_url=None)


@app.exception_handler(ConfigError)
async def _config_error(_: Request, exc: ConfigError) -> JSONResponse:  # pragma: no cover
    return _err(500, str(exc))


@app.exception_handler(ReadOnlyViolation)
async def _read_only_error(_: Request, exc: ReadOnlyViolation) -> JSONResponse:
    return _err(403, str(exc))


@app.exception_handler(Exception)
async def _unexpected(_: Request, exc: Exception) -> JSONResponse:
    # التفصيلُ لا يخرج: سلسلةُ الاتصال وأسمُ الجدول معلوماتٌ تكفي مهاجماً داخلياً،
    # وتُستبدَل بجملةٍ عربيةٍ واحدة + سطرٍ في سجلِّ الخدمة.
    return _err(500, "تعذّر إتمامُ الحساب التحليلي — راجع سجلَّ خدمة التحليلات")


@app.get("/live")
async def live() -> dict[str, Any]:
    """خفةُ حركةٍ بلا سرٍّ ولا قاعدة: يكفي للمراقبة أن العمليةَ حيّة."""
    return {"ok": True, "service": "shamstc-analytics", "version": VERSION}


@app.get("/health")
async def health(state: State = Depends(require_token)) -> JSONResponse:
    s = state.settings
    data: dict[str, Any] = {
        "service": "shamstc-analytics",
        "version": VERSION,
        "readOnly": True,
        "dsn": s.app_dsn.redacted(),
        "uptimeSeconds": round((dt.datetime.now(dt.timezone.utc) - state.started_at).total_seconds()),
        "limits": {"maxRows": s.max_rows, "queryTimeoutSec": s.query_timeout_sec},
        "warnings": s.warnings(),
        "db": {"reachable": False},
    }
    try:
        row = state.db.one("SELECT VERSION() AS v")
        data["db"] = {"reachable": True, "serverVersion": str(row.get("v", ""))}
        for table, col in (("UsageHourly", "BucketAt"), ("UsageDaily", "Day")):
            try:
                stat = state.db.one(
                    f"SELECT COUNT(*) AS rows_count, MIN(`{col}`) AS first_at, MAX(`{col}`) AS last_at "
                    f"FROM `{table}`")
                data["db"][table] = {
                    "rows": int(stat.get("rows_count") or 0),
                    "firstAt": _iso(stat.get("first_at")),
                    "lastAt": _iso(stat.get("last_at")),
                }
            except Exception as table_exc:  # جدولٌ غيرُ موجود بعدُ ليس عطلاً في الخدمة
                log.warning("جدولُ التلخيص %s غيرُ قابلٍ للقراءة: %s", table, table_exc)
                data["db"][table] = {"rows": 0, "error": "الجدول غيرُ جاهز — فعّل Analytics:RollupsEnabled"}
    except Exception as exc:
        data["db"] = {"reachable": False, "error": _db_reason(exc)}
        return _err(503, "قاعدةُ البيانات غيرُ reachable من خدمة التحليلات: " + data["db"]["error"])
    return JSONResponse({"ok": True, "data": data})


def _iso(value: Any) -> str | None:
    # datetime يقبل الفاصل، وdate لا يقبله إطلاقاً: تمريرُ sep إليه يُسقط اللوحة
    # اليومية بـ TypeError ويترك الساعية تعمل — ولا شيء في الاستجابة يقول لماذا.
    if isinstance(value, dt.datetime):
        return value.isoformat(sep=" ")
    if isinstance(value, dt.date):
        return value.isoformat()
    return None


def _db_reason(exc: Exception) -> str:
    text = str(exc)
    if "Access denied" in text:
        return "مرفوضٌ بالمستخدم أو كلمة السر"
    if "Unknown database" in text:
        return "قاعدةُ البيانات غيرُ موجودة"
    if "1146" in text or "does not exist" in text:
        # radacct يعيشُ حيث يعيشُ التطبيقُ في النشرِ المُرفَق؛ منفصلٌ في مكانٍ آخر
        # يعني أنَّ ANALYTICS_DB_NAME لا يشيرُ إلى القاعدةِ الصحيحة، لا أنَّ الخدمةَ معطوبة.
        return "جدولٌ غيرُ موجودٍ على هذه القاعدة — اضبط ANALYTICS_DB_NAME حيث تعيش الجداول"
    if any(k in text for k in ("Connection refused", "Can't connect", "timed out")):
        return "المنفذُ مرفوضٌ أو متأخر"
    return "خطأُ اتصال"


def _empty_stats() -> dict[str, Any]:
    """الفراغُ شكلٌ له نفس شكل الممتلئ: أصفارٌ لا مفتاحٌ ناقص، وإلا صارت كلُّ لوحةٍ
    تُقرأ «لا بيانات» عند أولِ موظفٍ مُقيَّدٍ لا يرى شيئاً."""
    return {"buckets": [], "totals": {"bytes": 0, "onlineSeconds": 0, "sessions": 0,
                                      "distinctClients": 0, "avgMbps": 0.0},
            "distribution": {}}


_MEASURES = ("client_id", "online_seconds", "bytes_in", "bytes_out", "sessions")


def _read(state: State, sql: str, params: list[object]) -> tuple[list[dict], bool]:
    """قراءةٌ خالصةٌ، وعندَ الفشلِ سببٌ عربيٌّ واحد: صفرٌ بلا سببٍ يُقرأ قراراً وهو عطبٌ.

    تُرجع الصفوفَ كما هي لا إطارَ pandas: كشفُ الشذوذِ حسابٌ على سطورٍ قليلةٍ لكلِّ
    بطاقةٍ في اليومِ، وإطارٌ فارغٌ يفرّقُ بين «لا بيانات» و«لم تصلْ القاعدة» بشكلٍ
    لا يراه القارئ.
    """
    try:
        return state.db.rows_capped(sql, params)
    except pymysql.MySQLError as exc:
        raise HTTPException(status_code=503,
                            detail="تعذّرت القراءةُ من قاعدة البيانات: " + _db_reason(exc)) from exc


def _series(sql: str, params: list[object], state: State, key: str) -> tuple[pd.DataFrame, bool]:
    # رسالةٌ عربيةٌ واحدة تصل إلى المتصفّح: اللوحةُ الفارغةُ بصمتٍ تُقرأ «لا
    # استهلاك»، والاتصالُ المعطّلُ يُقرأ «لا استهلاك» — والفرقُ قرارٌ لا صدفة.
    rows, truncated = _read(state, sql, params)
    frame = pd.DataFrame(rows)
    if frame.empty:
        return frame, truncated
    frame[key] = pd.to_datetime(frame[key])
    # SUM() يوصل من MySQL كـ Decimal، وعمودٌ من Decimal يبقى dtype من نوع object:
    # أيُّ كمّيةٍ (quantile) عليه تنفجر في وجهِ اللوحة لا في وجهِ البيانات.
    for column in _MEASURES:
        if column in frame:
            frame[column] = pd.to_numeric(frame[column], errors="coerce").fillna(0).astype("int64")
    return frame, truncated


def _stats(frame: pd.DataFrame, key: str) -> dict[str, Any]:
    """ملخّصٌ إحصائيٌّ واحد لكل سلسلة: المجموعاتُ والقنواتُ والزمنُ المتوسّط."""
    grouped = frame.groupby(key, as_index=False).agg(
        online_seconds=("online_seconds", "sum"),
        bytes_in=("bytes_in", "sum"),
        bytes_out=("bytes_out", "sum"),
        sessions=("sessions", "sum"),
        clients=("client_id", "nunique"),
    ).sort_values(key)
    total_bytes = int(grouped["bytes_in"].sum() + grouped["bytes_out"].sum())
    total_seconds = int(grouped["online_seconds"].sum())
    bytes_series = grouped["bytes_in"] + grouped["bytes_out"]
    peak = grouped.loc[bytes_series.idxmax()]
    return {
        "buckets": [
            {
                "at": _iso(row[key].to_pydatetime()),
                "onlineSeconds": int(row["online_seconds"]),
                "bytesIn": int(row["bytes_in"]),
                "bytesOut": int(row["bytes_out"]),
                "sessions": int(row["sessions"]),
                "clients": int(row["clients"]),
            }
            for _, row in grouped.iterrows()
        ],
        "totals": {
            "bytes": total_bytes,
            "onlineSeconds": total_seconds,
            "sessions": int(grouped["sessions"].sum()),
            "distinctClients": int(frame["client_id"].nunique()),
            "avgMbps": round(total_bytes * 8.0 / 1_000_000.0 / total_seconds, 3) if total_seconds else 0.0,
        },
        "distribution": {
            "bytesP50": int(bytes_series.quantile(0.50)),
            "bytesP95": int(bytes_series.quantile(0.95)),
            "bytesP99": int(bytes_series.quantile(0.99)),
            "bytesStd": int(bytes_series.std(ddof=0)) if len(bytes_series) > 1 else 0,
            "meanAbsDeviation": int((bytes_series - bytes_series.mean()).abs().mean()),
            "peakAt": _iso(peak[key].to_pydatetime()),
            "peakBytes": int(peak["bytes_in"] + peak["bytes_out"]),
        },
    }


@app.get("/v1/usage/hourly")
async def usage_hourly(
    request: Request,
    date_from: str | None = Query(None, alias="from"),
    date_to: str | None = Query(None, alias="to"),
    unrestricted: bool = Query(False),
    branch_ids: str | None = Query(None),
    client_id: int | None = Query(None),
    state: State = Depends(require_token),
) -> JSONResponse:
    start, end = _window(request, date_from, date_to, default_hours=48)
    scope = _scope_of(request, unrestricted, branch_ids)
    where, params = scope.where("u.ClientId")
    if client_id is not None:
        where += " AND u.ClientId = %s"
        params = params + [client_id]
    sql = (
        "SELECT u.BucketAt AS bucket_at, u.ClientId AS client_id, "
        "SUM(u.OnlineSeconds) AS online_seconds, SUM(u.BytesIn) AS bytes_in, "
        "SUM(u.BytesOut) AS bytes_out, SUM(u.Sessions) AS sessions "
        f"FROM UsageHourly u WHERE u.BucketAt >= %s AND u.BucketAt < %s AND {where} "
        "GROUP BY u.BucketAt, u.ClientId"
    )
    params = [start, end] + params
    frame, truncated = _series(sql, params, state, "bucket_at")
    data = _stats(frame, "bucket_at") if not frame.empty else _empty_stats()
    data.update({"from": _iso(start), "to": _iso(end), "grain": "hour",
                 "scope": scope.describe(), "truncated": truncated})
    return JSONResponse({"ok": True, "data": data,
                         "meta": {"readOnly": True, "grain": "hour", "truncated": truncated}})


@app.get("/v1/usage/daily")
async def usage_daily(
    request: Request,
    days: int = Query(30, ge=1, le=366),
    unrestricted: bool = Query(False),
    branch_ids: str | None = Query(None),
    client_id: int | None = Query(None),
    state: State = Depends(require_token),
) -> JSONResponse:
    scope = _scope_of(request, unrestricted, branch_ids)
    where, params = scope.where("d.ClientId")
    if client_id is not None:
        where += " AND d.ClientId = %s"
        params = params + [client_id]
    start = (dt.datetime.now() - dt.timedelta(days=days)).replace(hour=0, minute=0, second=0, microsecond=0)
    sql = (
        "SELECT d.Day AS day, d.ClientId AS client_id, "
        "SUM(d.OnlineSeconds) AS online_seconds, SUM(d.BytesIn) AS bytes_in, "
        "SUM(d.BytesOut) AS bytes_out, SUM(d.Sessions) AS sessions "
        f"FROM UsageDaily d WHERE d.Day >= %s AND {where} "
        "GROUP BY d.Day, d.ClientId"
    )
    params = [start] + params
    frame, truncated = _series(sql, params, state, "day")
    data = _stats(frame, "day") if not frame.empty else _empty_stats()
    data.update({"from": _iso(start), "days": days, "grain": "day",
                 "scope": scope.describe(), "truncated": truncated})
    return JSONResponse({"ok": True, "data": data,
                         "meta": {"readOnly": True, "grain": "day", "truncated": truncated}})


# ------------------------------------------------------------------ شذوذٌ (#124)


_TRUNCATED_WARNING = ("القراءةُ مقطوعةٌ عند سقفِ الصفوفِ (ANALYTICS_MAX_ROWS): ما يُرى "
                      "أدنى من الحقيقة — ضيّقِ النافذة أو ارفعِ السقف")


def _severity_counts(flags: list[dict]) -> dict[str, Any]:
    """عدٌّ لكلِّ خطورةٍ معَ الإجمالي: الشاشةُ تعلنُ «٣ حرجة» قبلَ أن تُسمّي أحداً."""
    out: dict[str, Any] = {k: 0 for k in anomaly.SEVERITY_RANK}
    for flag in flags:
        key = flag.get("severity", "info")
        out[key] = out.get(key, 0) + 1
    out["total"] = len(flags)
    return out


@app.get("/v1/anomalies/usage")
async def anomalies_usage(
    request: Request,
    days: int = Query(30, ge=2, le=366),
    unrestricted: bool = Query(False),
    branch_ids: str | None = Query(None),
    client_id: int | None = Query(None),
    zscore: float = Query(3.0, ge=1.0, le=10.0),
    iqr_mult: float = Query(1.5, ge=0.5, le=10.0, alias="iqr"),
    robust_z: float = Query(3.5, ge=1.0, le=10.0, alias="robust"),
    min_samples: int = Query(8, ge=3, le=366),
    spike_factor: float = Query(5.0, ge=2.0, le=100.0, alias="spike"),
    limit: int = Query(200, ge=1, le=1000),
    state: State = Depends(require_token),
) -> JSONResponse:
    """أيُّ بطاقةٍ خرجتْ على عادةِ أيّامِها هي، لا على متوسّطِ السوق.

    القراءةُ من `UsageDaily` لا من `radacct`: أساسٌ وسطيٌّ لثلاثينَ يوماً يحتاجُ
    سطراً في اليومِ لا ألفَ جلسة. والسقوفُ تصلُ من اللوحةِ لأنَّ «شاذّ» كلمةٌ
    نسبيةٌ، ولمن يقرأُ أن يريدَ ثلاثَ انحرافاتٍ لا أربعاً. والنطاقُ مُطبَّقٌ هنا كما
    في كلِّ مسارٍ آخر: من لا يملكُ البطاقةَ لا يرى عادتَها.
    """
    scope = _scope_of(request, unrestricted, branch_ids)
    where, params = scope.where("d.ClientId")
    if client_id is not None:
        where += " AND d.ClientId = %s"
        params = params + [client_id]
    start = (dt.datetime.now() - dt.timedelta(days=days)).replace(
        hour=0, minute=0, second=0, microsecond=0)
    sql = (
        "SELECT d.ClientId AS client_id, d.Day AS day, "
        "SUM(d.OnlineSeconds) AS online_seconds, "
        "SUM(d.BytesIn) + SUM(d.BytesOut) AS bytes, "
        "SUM(d.Sessions) AS sessions "
        f"FROM UsageDaily d WHERE d.Day >= %s AND {where} "
        "GROUP BY d.ClientId, d.Day"
    )
    raw, truncated = _read(state, sql, [start] + params)
    rows = [{"client_id": r.get("client_id"), "at": _iso(r.get("day")),
             "bytes": float(r.get("bytes") or 0),
             "online_seconds": int(r.get("online_seconds") or 0),
             "sessions": int(r.get("sessions") or 0)} for r in raw]
    flags = anomaly.usage_anomalies(rows, zscore=zscore, iqr_mult=iqr_mult,
                                    robust_z=robust_z, min_samples=min_samples,
                                    spike_factor=spike_factor)
    data: dict[str, Any] = {
        "flags": flags[:limit],
        "counts": _severity_counts(flags),
        "scanned": {"rows": len(rows), "clients": len({r["client_id"] for r in rows})},
        "thresholds": {"zscore": zscore, "iqr": iqr_mult, "robustZ": robust_z,
                       "minSamples": min_samples, "spikeFactor": spike_factor},
        "from": _iso(start), "days": days, "grain": "day",
        "scope": scope.describe(), "truncated": truncated,
    }
    if truncated:
        data["warning"] = _TRUNCATED_WARNING
    return JSONResponse({"ok": True, "data": data,
                         "meta": {"readOnly": True, "grain": "day", "truncated": truncated}})


@app.get("/v1/anomalies/sessions")
async def anomalies_sessions(
    request: Request,
    hours: int = Query(168, ge=1, le=24 * 92),
    unrestricted: bool = Query(False),
    branch_ids: str | None = Query(None),
    client_id: int | None = Query(None),
    flap_count: int = Query(12, ge=3, le=2000),
    flap_seconds: int = Query(60, ge=1, le=3600),
    flap_minutes: int = Query(120, ge=5, le=1440),
    stale_days: int = Query(3, ge=1, le=90),
    spike_factor: float = Query(5.0, ge=2.0, le=100.0, alias="spike"),
    limit: int = Query(200, ge=1, le=1000),
    state: State = Depends(require_token),
) -> JSONResponse:
    """أربعةُ أنماطٍ لا تُرى في جداولِ التلخيص: flap وstale وspike وghost.

    القراءةُ من `radacct` مباشرةً لأنَّ الأنماطَ زمنيةٌ لا مجاميع: مئةُ جلسةٍ قصيرةٍ
    في ساعتينِ تُساوي في `UsageDaily` جلسةً واحدةً طويلة، والفرقُ بينَهما هو السؤالُ
    المطروح. والجلساتُ المفتوحةُ تدخلُ كلُّها مهما بَلَغَ عمرُها، لأنَّ ما يبحثُ عنه
    المشغّلُ في `stale` هو بالضبطِ تلكَ التي نسِيَها المحاسبُ مفتوحةً منذَ أسبوعٍ —
    فنافذةُ الساعاتِ حدٌّ للمبتدِئاتِ لا للمفتوحات.

    الاسمُ يُطابَقُ بوجهَيهِ: كاملاً وبلا مملكةٍ، كما يفعلُ `RadiusSessionService`؛
    فبطاقةٌ مخزَّنةٌ بـ `user@realm` لا يجوزُ أن يستقرَّ استهلاكُ صاحبِها في الصفر.
    """
    scope = _scope_of(request, unrestricted, branch_ids)
    end = dt.datetime.now()
    start = end - dt.timedelta(hours=hours)
    cards = "COALESCE(card.Id, other.Id)"
    where, params = scope.where(cards, alias="sc")
    if client_id is not None:
        where += f" AND {cards} = %s"
        params = params + [client_id]
    sql = (
        "SELECT a.username AS username, a.acctstarttime AS started, "
        "a.acctstoptime AS stopped, a.acctupdatetime AS updated, "
        "a.acctsessiontime AS seconds, "
        "COALESCE(a.acctinputoctets, 0) + COALESCE(a.acctoutputoctets, 0) AS bytes, "
        "a.acctsessionid AS session_id, a.nasipaddress AS nas_ip, "
        f"{cards} AS client_id "
        "FROM radacct a "
        "LEFT JOIN Clients card ON card.Username = SUBSTRING_INDEX(a.username, '@', 1) "
        "LEFT JOIN Clients other ON other.Username = a.username AND card.Id IS NULL "
        "WHERE ((a.acctstarttime >= %s AND a.acctstarttime < %s) "
        f"OR a.acctstoptime IS NULL) AND {where}"
    )
    raw, truncated = _read(state, sql, [start, end] + params)
    rows = []
    for r in raw:
        closed = r.get("stopped") is not None
        rows.append({
            "username": r.get("username"),
            "started": r.get("started"), "stopped": r.get("stopped"),
            "updated": r.get("updated"), "is_open": not closed,
            "seconds": int(r["seconds"]) if closed and r.get("seconds") else None,
            "bytes": int(r.get("bytes") or 0),
            "session_id": r.get("session_id"), "nas_ip": r.get("nas_ip"),
            "client_id": r.get("client_id"), "unlisted": r.get("client_id") is None,
        })
    found = anomaly.session_anomalies(
        rows, now=end, flap_count=flap_count, flap_max_seconds=flap_seconds,
        flap_window=dt.timedelta(minutes=flap_minutes),
        stale_after=dt.timedelta(days=stale_days), spike_factor=spike_factor)
    data: dict[str, Any] = {
        "flags": anomaly.flatten([], found)[:limit],
        "patterns": {k: v[:limit] for k, v in found.items()},
        "counts": anomaly.counts(found),
        "thresholds": {"flapCount": flap_count, "flapSeconds": flap_seconds,
                       "flapWindowMinutes": flap_minutes, "staleDays": stale_days,
                       "spikeFactor": spike_factor},
        "scanned": {"sessions": len(rows),
                    "names": len({anomaly.bare(r["username"]) for r in rows})},
        "from": _iso(start), "to": _iso(end), "hours": hours,
        "scope": scope.describe(), "truncated": truncated,
    }
    if truncated:
        data["warning"] = _TRUNCATED_WARNING
    return JSONResponse({"ok": True, "data": data,
                         "meta": {"readOnly": True, "grain": "session", "truncated": truncated}})


# ------------------------------------------------------------------ انقطاعٌ (#125)


def _churn_guard(days: int, observation_days: int, label_days: int) -> None:
    # نوافذُ لا تتّسعُ لها المدّةُ تُنتجُ «no_data» تبدو عطباً في القاعدة، والسببُ
    # سطرٌ في الطلبِ لا سطرٌ في السجلّ.
    if days < observation_days + label_days:
        raise HTTPException(
            status_code=400,
            detail=(f"أيّامُ الطلبِ {days} لا تتّسعُ لنافذةِ نظرٍ {observation_days} "
                    f"ونافذةِ حكمٍ {label_days} — وسّعِ المدّةَ أو قلّلِ النافذتينِ"))


def _churn_scan(state: State, scope: Scope, days: int,
                now: dt.datetime) -> tuple[list[dict], bool, dt.datetime]:
    """سطورُ `UsageDaily` كما هي: لا إطارَ ولا تحويلَ، لأنَّ النموذجَ يقرأُ يوماً ببطاقةٍ.

    لا مرشّحَ لبطاقةٍ هنا قصداً: النموذجُ يتدرّبُ على السكّانِ لا على بطاقةٍ واحدة،
    وحصرُ القراءةِ بمشتركٍ واحدٍ يتركُ تدريباً بعيّنةٍ واحدةٍ ومقاييسَ لا معنى لها.
    التضييقُ ببطاقةٍ يجري في الدرجاتِ فقط، عبر `score_only`.
    """
    where, params = scope.where("d.ClientId")
    start = now.replace(hour=0, minute=0, second=0, microsecond=0) - dt.timedelta(days=days)
    sql = (
        "SELECT d.ClientId AS client_id, d.Day AS day, "
        "SUM(d.OnlineSeconds) AS online_seconds, "
        "SUM(d.BytesIn) + SUM(d.BytesOut) AS bytes, "
        "SUM(d.Sessions) AS sessions "
        f"FROM UsageDaily d WHERE d.Day >= %s AND {where} "
        "GROUP BY d.ClientId, d.Day"
    )
    raw, truncated = _read(state, sql, [start] + params)
    rows = [{"client_id": r.get("client_id"), "day": r.get("day"),
             "online_seconds": int(r.get("online_seconds") or 0),
             "bytes": int(r.get("bytes") or 0),
             "sessions": int(r.get("sessions") or 0)} for r in raw]
    return rows, truncated, start


def _churn_shape(result: dict[str, Any], scope: Scope, *, days: int, start: dt.datetime,
                 truncated: bool, with_scores: bool, limit: int,
                 client_id: int | None) -> dict[str, Any]:
    """شكلٌ واحدٌ يبنيهِ المسارانِ: لوحةُ النموذجِ ولوحةُ الدرجاتِ لا تُنتجانِ رقماً مختلفاً."""
    model = dict(result["model"])
    model["features"] = result["features"]
    model["descriptive"] = result["descriptive"]
    data: dict[str, Any] = {
        "status": result["status"], "reason": result["reason"], "asOf": result["asOf"],
        "windows": result["windows"], "split": result["split"], "counts": result["counts"],
        "baseRate": result["baseRate"], "model": model, "reference": result["reference"],
        "bands": result["bands"], "warnings": list(result["warnings"]),
        "metrics": result["metrics"], "grain": "day",
        "from": _iso(start), "days": days, "scope": scope.describe(),
        "truncated": truncated, "scoresIncluded": with_scores,
    }
    if with_scores:
        data["scores"] = result["scores"][:limit]
        if client_id is not None:
            data["scoredClient"] = client_id
            data["trainedOn"] = "السكّانُ في النطاقِ لا البطاقةُ وحدَها"
            if not data["scores"]:
                data["warning"] = (f"البطاقةُ {client_id} لا سطورَ تلخيصٍ لها في هذا النطاقِ "
                                   "والمدّةِ — هذا «لا تاريخَ» لا «احتمالٌ صفر»")
        if truncated:
            data["warning"] = _TRUNCATED_WARNING
    return data


@app.get("/v1/churn/model")
async def churn_model(
    request: Request,
    days: int = Query(150, ge=30, le=730),
    observation_days: int = Query(45, ge=7, le=366),
    label_days: int = Query(21, ge=3, le=120),
    stride_days: int = Query(7, ge=1, le=60),
    train_share: float = Query(0.7, gt=0.0, lt=1.0),
    threshold: float = Query(0.5, gt=0.0, lt=1.0),
    min_history_days: int = Query(3, ge=1, le=90),
    unrestricted: bool = Query(False),
    branch_ids: str | None = Query(None),
    state: State = Depends(require_token),
) -> JSONResponse:
    """النموذجُ ومقاييسُهُ معلَنةً: أيُّ وزنٍ ولأيِّ سمةٍ، وعلى أيِّ فاصلٍ زمنيٍّ قِسنا.

    لا درجةَ بطاقةٍ هنا: هذه اللوحةُ تجيبُ «هل يصلحُ هذا النموذجُ للثقةِ بهِ أصلاً»،
    فتُرجِعُ AUC والخلطيةَ والمعايرةَ معَ معدّلِ الانقطاعِ الأساسيّ ومرجعَينِ ساذجَينِ
    (صمتُ البطاقةِ وحدهُ، والتنبّؤُ الثابتُ). رقمٌ واحدٌ بلا أساسٍ يُقرأ نجاحاً وهو
    صدفةٌ — لذلكَ يُرجَعُ المرجعانِ لا الرأيُ فيهما.
    """
    _churn_guard(days, observation_days, label_days)
    scope = _scope_of(request, unrestricted, branch_ids)
    # ساعةٌ واحدةٌ للرحلةِ كلِّها: نافذةُ القراءةِ وأفقُ التدريجِ من «الآنَ» نفسِها،
    # وإلا تجاوزَ الطلبُ منتصفَ الليلِ بينَ استدعاءَينِ فافترقتِ اللوحتانِ بسببِ تقويمٍ
    # لا بسبِ بيانات.
    now = dt.datetime.now()
    rows, truncated, start = _churn_scan(state, scope, days, now)
    result = churn.analyze(rows, now=now, observation_days=observation_days,
                           label_days=label_days, stride_days=stride_days,
                           train_share=train_share, threshold=threshold,
                           min_history_days=min_history_days, limit=0)
    data = _churn_shape(result, scope, days=days, start=start, truncated=truncated,
                        with_scores=False, limit=0, client_id=None)
    return JSONResponse({"ok": True, "data": data,
                         "meta": {"readOnly": True, "grain": "day", "truncated": truncated}})


@app.get("/v1/churn/scores")
async def churn_scores(
    request: Request,
    days: int = Query(150, ge=30, le=730),
    observation_days: int = Query(45, ge=7, le=366),
    label_days: int = Query(21, ge=3, le=120),
    stride_days: int = Query(7, ge=1, le=60),
    train_share: float = Query(0.7, gt=0.0, lt=1.0),
    threshold: float = Query(0.5, gt=0.0, lt=1.0),
    min_history_days: int = Query(3, ge=1, le=90),
    limit: int = Query(100, ge=1, le=1000),
    unrestricted: bool = Query(False),
    branch_ids: str | None = Query(None),
    client_id: int | None = Query(None),
    state: State = Depends(require_token),
) -> JSONResponse:
    """مَن يحتملُ أن ينقطعَ في النافذةِ القادمةِ — بدرجاتٍ على المقطعِ الأحدثِ لا بحكمٍ بعدَ الواقعة.

    الدرجاتُ تُحسَبُ بنموذجِ `/v1/churn/model` نفسِهِ: دالةٌ خالصةٌ واحدةٌ تقرأُ
    السطورَ، فلا تُعرَضُ بطاقةٌ «مرتفعةَ الخطرِ» في لوحةٍ ومقبولةً في أخرى. وكلُّ
    درجةٍ تصلُ معَ أسبابِها العربيةِ لا معَ رقمٍ مجرّد، لأنَّ «احتمالٌ ٨٢٪» وحدهُ لا
    يدفعُ أحداً لاتّخاذِ إجراء.
    """
    _churn_guard(days, observation_days, label_days)
    scope = _scope_of(request, unrestricted, branch_ids)
    now = dt.datetime.now()
    rows, truncated, start = _churn_scan(state, scope, days, now)
    result = churn.analyze(rows, now=now, observation_days=observation_days,
                           label_days=label_days, stride_days=stride_days,
                           train_share=train_share, threshold=threshold,
                           min_history_days=min_history_days, score_only=client_id,
                           limit=limit)
    data = _churn_shape(result, scope, days=days, start=start, truncated=truncated,
                        with_scores=True, limit=limit, client_id=client_id)
    return JSONResponse({"ok": True, "data": data,
                         "meta": {"readOnly": True, "grain": "day", "truncated": truncated}})
