"""كشفُ الشاذِّ (#124): أين خرجَ الاستهلاكُ عن عادةِ صاحبِه، لا عن متوسطِ السوق.

ثلاثُ ملاحظاتَ تحكمُ كلَّ رقمٍ هنا، وكلُّها نتيجةُ ما يُرى في قواعدَ حقيقية:

1. **الأساسُ لصاحبِ الرقمِ لا للجمع.** مشتركٌ منزليٌّ يستهلك ٢ جيجابايتٍ يومياً ثم
   يستهلك ٢٠ ليست شذوذاً في مقياسِ من يبيع على عشرينَ ألفِ بطاقة؛ العادةُ الشخصيةُ هي
   الخطُّ المرجعيّ، والمتوسّطُ العامُّ يخفي الشذَّ الذي صنعه.
2. **الوسيطُ لا المتوسّطُ الحسابيّ.** شهرٌ واحدٌ فيه تنزيلٌ ضخِمُ يرفعُ المتوسّطَ ويُنقصُ
   بيتَ الانحراف، فيختبئُ الشذُّ داخلَ أساسِه؛ الوسيطُ مع MAD (الوسيطُ المطلَقِيُّ
   للانحرافِ) لا يتحرّكُ بأربعةِ أسطُرٍ متطرّفة.
3. **الكشفُ وصفٌ لا حكم.** لا شيءَ هنا يعلّقُ حساباً ولا يرسلُ إنذاراً: يرجعُ رقمٌ
   وسببُه وأساسُه، والقرارُ — ككلِّ قرارٍ في المنصّة — في .NET ومن يملكُ `analytics.view`.

المدخلاتُ قوائمُ قواميسَ بسيطةِ الأشكالِ (ما ترجعُه SQL مباشرةً)، والدوالُ خالصةٌ لا
تصلُ إلى قاعدةٍ ولا إلى ساعةٍ: تُمتَحَنُ على أرقامٍ محسوبةٍ اليدِ في
`tests/test_anomaly.py` قبلَ أن يراها أحدٌ في لوحة.
"""
from __future__ import annotations

import datetime as dt
from collections import defaultdict
from statistics import median
from typing import Any, Iterable

# خطورةٌ ثلاثٌ ثابتةُ الترتيب: اللوحةُ ترتّبُ بها، والاختبارُ يقيسُ بها.
SEVERITY_RANK = {"info": 0, "warn": 1, "critical": 2}


# ------------------------------------------------------------------ أساسٌ رقمي


def quantile(values: list[float], q: float) -> float:
    """كمّيّةٌ بخطٍّ بينيٍّ بين القريبَينِ (نفسُ ما يفعله numpy افتراضياً).

    لا مكتبةَ هنا: «القيمُ نفسها تُرجعُ الرقمَ نفسَه» شرطٌ يُمتَحَنُ في اختبارٍ،
    وأيُّ طريقةِ تقريبٍ أخرى تجعلُ حدَّ الإنذارِ يتحرّكُ بينَ إصدارَينِ بلا سببٍ يُذكر.
    """
    if not values:
        return 0.0
    xs = sorted(values)
    if len(xs) == 1:
        return float(xs[0])
    pos = max(0.0, min(1.0, q)) * (len(xs) - 1)
    lo = int(pos)
    hi = min(lo + 1, len(xs) - 1)
    frac = pos - lo
    return float(xs[lo]) * (1.0 - frac) + float(xs[hi]) * frac


def mad(values: list[float], centre: float | None = None) -> float:
    """الوسيطُ المطلَقِيُّ للانحرافِ — مقياسُ تشتّتٍ لا يزيحُه التطرّفُ نفسُه."""
    if not values:
        return 0.0
    c = float(median(values)) if centre is None else float(centre)
    return float(median([abs(float(v) - c) for v in values]))


def baseline(values: list[float]) -> dict[str, Any]:
    """ما يُبنى عليهِ الحكمُ لعيّنةٍ واحدة: مركزُها وتشتّتُها وحدودُها."""
    xs = [float(v) for v in values]
    med = float(median(xs)) if xs else 0.0
    spread = mad(xs, med)
    q1, q3 = quantile(xs, 0.25), quantile(xs, 0.75)
    mean = sum(xs) / len(xs) if xs else 0.0
    var = sum((v - mean) ** 2 for v in xs) / len(xs) if xs else 0.0
    return {
        "n": len(xs),
        "median": round(med, 3),
        "mean": round(mean, 3),
        "std": round(var ** 0.5, 3),
        "mad": round(spread, 3),
        "p95": round(quantile(xs, 0.95), 3),
        "q1": round(q1, 3),
        "q3": round(q3, 3),
        "iqr": round(q3 - q1, 3),
    }


def _robust_z(value: float, med: float, spread: float) -> float:
    # 0.6745 = كمّيةُ التطابقِ بين MAD والانحرافِ المعياريِّ في التوزيعِ الطبيعيّ.
    return 0.0 if spread <= 0 else (float(value) - med) * 0.6745 / spread


# ------------------------------------------------------------- شذوذُ الاستهلاك


def usage_anomalies(rows: list[dict], *, zscore: float = 3.0, iqr_mult: float = 1.5,
                    robust_z: float = 3.5, min_samples: int = 8,
                    spike_factor: float = 5.0, column: str = "bytes") -> list[dict]:
    """كلُّ بطاقةٍ تُقارَنُ بعاداتِها اليوميةِ خلالَ المدّةِ المرسلةِ لا بجيرانِها.

    بطاقةٌ بلا تاريخٍ كافٍ (`n < min_samples`) تُحاكَمُ على أساسٍ مجمّعٍ من كلِّ
    البطاقاتِ في النافذةِ نفسِها، ويُعلَنُ ذلكَ في الحقلِ `baseline` لأنَّ «احتمالٌ
    ضعيفُ الدليلِ» غيرُ «لا شذوذَ» — والكذبُ هنا يُطفئُ عينَ المشغّلِ على مشترِكٍ حقيقيّ.
    """
    if not rows:
        return []

    by_client: dict[Any, list[dict]] = defaultdict(list)
    for row in rows:
        by_client[row.get("client_id")].append(row)

    pooled = baseline([float(r.get(column) or 0) for r in rows])
    flags: list[dict] = []

    for client_id, group in by_client.items():
        values = [float(r.get(column) or 0) for r in group]
        own = len(values) >= max(2, min_samples)
        base = baseline(values) if own else pooled
        base = dict(base)
        base["n"] = len(values)
        upper = base["q3"] + iqr_mult * base["iqr"]

        for row in group:
            value = float(row.get(column) or 0)
            rz = _robust_z(value, base["median"], base["mad"])
            sz = 0.0 if base["std"] <= 0 else (value - base["mean"]) / base["std"]
            beyond_iqr = upper > 0 and value > upper
            beyond_robust = base["mad"] > 0 and rz >= robust_z
            beyond_z = base["std"] > 0 and sz >= zscore
            if not (beyond_iqr or beyond_robust or beyond_z):
                continue

            ratio = (value / base["median"]) if base["median"] > 0 else float("inf")
            methods = [name for name, hit in (
                ("iqr", beyond_iqr), ("robust_z", beyond_robust), ("zscore", beyond_z)) if hit]
            severity = ("critical" if ratio >= spike_factor or rz >= 2 * robust_z
                        else "warn" if beyond_robust or beyond_z else "info")
            flags.append({
                "kind": "usage",
                "clientId": client_id,
                "at": _stamp(row.get("at")),
                "value": round(value, 3),
                "bytes": round(float(row.get("bytes") or value), 3),
                "onlineSeconds": row.get("online_seconds"),
                "sessions": row.get("sessions"),
                "severity": severity,
                "methods": methods,
                "robustZ": round(rz, 3),
                "zScore": round(sz, 3),
                "ratioToMedian": round(ratio, 3) if ratio != float("inf") else None,
                "baseline": base,
                "baselineKind": "own" if own else "pooled",
                "why": _why_usage(severity, ratio, rz, base),
            })

    return _sort_flags(flags)


def _why_usage(severity: str, ratio: float, rz: float, base: dict) -> str:
    """الجملةُ التي تصلُ للمشغّلِ: رقمٌ وسببٌ وحدٌّ، لا مصطلحٌ إحصائيّ وحده."""
    if ratio == float("inf"):
        return f"استهلاكٌ {severity} على أساسٍ وسطيٍّ صفر: لم يسجّلْ هذا المشتركُ شيئاً قبلَ اليومِ أصلاً"
    if severity == "critical":
        return (f"مثلاُ ما جرتْ عليه عادةُ هذا المشتركِ ({ratio:.1f}×) — "
                f"الوسيطُ {base['median']:.0f} والحَدُّ {base['q3'] + 1.5 * base['iqr']:.0f}")
    if severity == "warn":
        return f"خرجَ عن تشتّتِ عادتِه (انحرافٌ معياريٌّ متينٌ {rz:.1f}× مقابل وسيطٍ {base['median']:.0f})"
    return f"فوقَ الحدِّ العلويِّ للربيعِ الأولِ/الثالثِ فقط، والوسيطُ {base['median']:.0f}"


# -------------------------------------------------------------- شذوذُ الجلسات


def session_anomalies(rows: list[dict], *, now: dt.datetime | None = None,
                      flap_count: int = 12, flap_max_seconds: int = 60,
                      flap_window: dt.timedelta = dt.timedelta(hours=2),
                      stale_after: dt.timedelta = dt.timedelta(days=3),
                      spike_factor: float = 5.0, min_spike_samples: int = 5) -> dict[str, list[dict]]:
    """أربعةُ أنماطٍ تُرى في `radacct` ولا تُرى في أيِّ جدولِ تلخيص.

    كلُّ نمطٍ منها حقنَه مولّدُ المحاكاةِ (#123) عمداً: `spike` و`stale` و`flap`
    و`ghost` — فلا يُقالُ «الكاشفُ يعملُ» حتى يُرى كلُّ واحدٍ منها مسمّىً باسمِه.
    """
    now = now or dt.datetime.now()
    out: dict[str, list[dict]] = {"flap": [], "stale": [], "spike": [], "ghost": []}

    by_user: dict[str, list[dict]] = defaultdict(list)
    for row in rows:
        name = bare(row.get("username"))
        by_user[name].append(row)

    pooled_bytes = baseline([float(r.get("bytes") or 0) for r in rows])

    for name, group in sorted(by_user.items()):
        group.sort(key=lambda r: _when(r.get("started")) or dt.datetime.min)

        short = [r for r in group if _duration(r) <= flap_max_seconds]
        hit = _busiest_window(short, flap_window)
        if hit and len(hit[0]) >= flap_count:
            window_rows, (w_from, w_to) = hit
            out["flap"].append({
                "kind": "flap", "username": name, "severity": "warn",
                "count": len(window_rows), "from": _stamp(w_from), "to": _stamp(w_to),
                "bytes": sum(int(r.get("bytes") or 0) for r in window_rows),
                "nasIps": sorted({str(r.get("nas_ip") or "") for r in window_rows if r.get("nas_ip")}),
                "why": f"{len(window_rows)} جلسةً قصيرةً (≤ {flap_max_seconds}ث) في "
                       f"{int(flap_window.total_seconds() // 60)} دقيقة — بطاقةٌ تفصلُ وتعودُ لا مشتركٌ يستعملُ الشبكة",
            })

        for row in group:
            if not _is_open(row):
                continue
            last = _when(row.get("updated")) or _when(row.get("started"))
            age = (now - last) if last else dt.timedelta(0)
            if age >= stale_after:
                out["stale"].append({
                    "kind": "stale", "username": name, "severity": "warn",
                    "startedAt": _stamp(_when(row.get("started"))), "lastUpdateAt": _stamp(last),
                    "openHours": round(age.total_seconds() / 3600.0, 1),
                    "sessionId": row.get("session_id"),
                    "nasIp": row.get("nas_ip"),
                    "why": f"جلسةٌ مفتوحةٌ منذُ {age.days} يوماً بلا إشارةِ إيقافِ — "
                           "إمّا أن المحاسبَ صامتٌ عن هذا البرجِ أو أن البطاقةَ سقطتْ من المحاسبِ الحيّ",
                })

        ghost_rows = [r for r in group if r.get("unlisted")]
        if ghost_rows:
            out["ghost"].append({
                "kind": "ghost", "username": name, "severity": "info",
                "count": len(ghost_rows),
                "bytes": sum(int(r.get("bytes") or 0) for r in ghost_rows),
                "firstAt": _stamp(_when(ghost_rows[0].get("started"))),
                "lastAt": _stamp(_when(ghost_rows[-1].get("started"))),
                "why": "جلساتٌ باسمٍ لا بطاقةَ له في `clients` — استهلاكٌ يُحسَى في الصفرِ لا في صاحبِه، "
                       "وغالباً اسمٌ حُذفتْ بطاقتُه وبقيَ في المحاسبِ أو اسمٌ يكتبُه روترٌ غيرُ مضبوط",
            })

        values = [float(r.get("bytes") or 0) for r in group]
        own = len(values) >= min_spike_samples
        base = baseline(values) if own else pooled_bytes
        for row in group:
            value = float(row.get("bytes") or 0)
            if base["median"] <= 0 or value < spike_factor * base["median"]:
                continue
            out["spike"].append({
                "kind": "spike", "username": name, "severity": "critical" if own else "warn",
                "at": _stamp(_when(row.get("started"))), "bytes": int(value),
                "seconds": _duration(row),
                "ratioToMedian": round(value / base["median"], 3),
                "baselineKind": "own" if own else "pooled",
                "sessionId": row.get("session_id"),
                "why": f"{value / base['median']:.1f}× من وسيطِ جلساتِ هذا الاسمِ "
                       f"({base['median']:.0f} بايت) في جلسةٍ واحدة",
            })

    for items in out.values():
        items.sort(key=lambda f: (-SEVERITY_RANK.get(f["severity"], 0),
                                  -int(f.get("bytes") or 0), str(f.get("username"))))
    return out


def _busiest_window(rows: list[dict], window: dt.timedelta) -> tuple[list[dict], tuple[dt.datetime, dt.datetime]] | None:
    """أكثرُ نافذةٍ زمنيّةٍ ازدحاماً بينَ جلساتٍ قصيرةٍ مرتّبةٍ بالبداية."""
    times = [( _when(r.get("started")), r) for r in rows if _when(r.get("started"))]
    if not times:
        return None
    best: tuple[int, int] | None = None
    for i, (start, _) in enumerate(times):
        j = i
        while j < len(times) and times[j][0] - start < window:
            j += 1
        if best is None or (j - i) > best[0]:
            best = (j - i, i)
    count, i = best
    return [r for _, r in times[i:i + count]], (times[i][0], times[i + count - 1][0])


# --------------------------------------------------------------------- تجميع


def flatten(usage: Iterable[dict], sessions: dict[str, list[dict]]) -> list[dict]:
    """قائمةٌ واحدةُ مرتّبةٌ للوحةٍ تعرضُ «الأشدَّ أولاً» بلا أن تعرفَ من أين جاءَ كلُّ سطر."""
    all_flags = list(usage) + [f for items in sessions.values() for f in items]
    return _sort_flags(all_flags)


def _sort_flags(flags: list[dict]) -> list[dict]:
    flags.sort(key=lambda f: (
        -SEVERITY_RANK.get(f.get("severity", "info"), 0),
        -float(f.get("value") or f.get("bytes") or 0),
        str(f.get("at") or f.get("startedAt") or ""),
    ))
    return flags


def counts(sessions: dict[str, list[dict]]) -> dict[str, int]:
    """عدٌّ لكلِّ نمطٍ معَ الإجمالي: اللوحةُ تحتاجُ «كم» قبلَ «مَن»."""
    out = {k: len(v) for k, v in sessions.items()}
    out["total"] = sum(out[k] for k in sessions)
    return out


# ----------------------------------------------------------------- أدواتٌ داخلية


def bare(username: Any) -> str:
    """الاسمُ بلا مملكةٍ، كما يملكُه `clients` لا كما يكتبُه روترٌ في المحاسب."""
    text = str(username or "")
    return text.split("@", 1)[0] if "@" in text else text


def _when(value: Any) -> dt.datetime | None:
    if isinstance(value, dt.datetime):
        return value
    if isinstance(value, dt.date):
        return dt.datetime.combine(value, dt.time())
    return None


def _stamp(value: Any) -> str | None:
    """خاتمٌ زمنيٌّ في الردِّ نصٌّ لا كائنُ datetime.

    اللوحةُ تقرأ JSON، و`JSONResponse` يسقط على datetime بسببٍ لا يُرى في الاختبارِ
    وحده: فالنصوصُ تخرجُ من هنا، والحسابُ يبقى على الكائناتِ الحقيقية.
    """
    if isinstance(value, dt.datetime):
        return value.isoformat(sep=" ")
    if isinstance(value, dt.date):
        return value.isoformat()
    if isinstance(value, str):
        return value
    return None


def _is_open(row: dict) -> bool:
    if row.get("is_open") is not None:
        return bool(row["is_open"])
    if row.get("open") is not None:
        return bool(row["open"])
    return row.get("stopped") is None


def _duration(row: dict) -> int:
    """ثواني الجلسةِ كما يقرأُها التلخيصُ: الموقوفةُ بطولِها، والمفتوحةُ حتى آخرِ تحديثٍ لا حتى الآن."""
    seconds = row.get("seconds")
    if seconds is not None:
        return int(seconds)
    started = _when(row.get("started"))
    if started is None:
        return 0
    tail = _when(row.get("stopped")) or _when(row.get("updated")) or started
    return max(0, int((tail - started).total_seconds()))
