"""نموذجُ تنبّؤِ الانقطاع (#125): احتمالُ أن يتوقّفَ هذا المشتركُ عن الاستعمال، وبأيِّ مقياسٍ قِسنا أنفسَنا.

أربعُ ملاحظاتٍ تحكمُ كلَّ رقمٍ هنا:

1. **الانقطاعُ توقّفُ استعمالٍ لا حالةُ عمود.** لا يملكُ أحدٌ في القاعدةِ عمودَ
   «retained» تُقرأ منه الحقيقة؛ فالتسميةُ قابلةٌ للمراجعةِ بسطرَينِ SQL: بطاقةٌ كان
   لها نشاطٌ في نافذةِ النظرِ ولم يكن لها ثانيةٌ واحدةٌ في نافذةِ الحكمِ بعدَها.
   تسميةٌ كهذه تُناقَشُ، أمّا الرأيُ المخفيُّ في وزنٍ لا يُناقَش.
2. **الانقسامُ زمنيٌّ لا عشوائيٌّ.** البطاقةُ الواحدةُ تظهرُ في عدّةِ مقاطعَ زمنية،
   وتوزيعُها العشوائيُّ على التدريبِ والاختبارِ يضعُ جارتَها في المستقبلِ داخلَ ما
   تعلّمَ منهُ النموذج، فترتفعُ الأرقامُ ولا يصيرُ التنبّؤُ أفضل. المقاطعُ القديمةُ
   تعلّمُ والمتأخّرةُ تُقاسُ عليها، والفرقُ بينَهما يُختبَرُ لا يُفترَض.
3. **المقاييسُ تُعلَنُ ولا تُلمَّح.** AUC والخلطيةُ ودقّةُ الاسترجاعِ ومعايرةُ الأرباعِ
   تُرجَعُ معَ معدّلِ الانقطاعِ الأساسيّ: «AUC 0.58» على قاعدةٍ ينقطعُ منها ٣٪ شهرياً
   لا يعني شيئاً، و«0.58 مقابلَ 0.51 لقاعدةِ آخرِ جلسةٍ وحدَها» يعني.
4. **الحسابُ يدويٌّ لا بمكتبة.** انحدارٌ لوجستيّ كاملُ الدفعةِ بأوزانٍ صفرٍ ابتدائياً،
   بلا خلطٍ ولا بذرةِ عشوائية: التشغيلُ الثاني على البياناتِ نفسِها يُرجعُ الأوزانَ
   حرفياً، وهو شرطٌ يُمتَحَنُ في ``tests/test_churn.py`` لا وعدٌ في تعليق. سكايكِرن
   لهُ حلّالاتٌ يختلفُ تقاربُها بينَ إصدارَينِ، ولا شيءَ هنا يستحقُّ هذا الفرقَ مقابلَ
   رقمٍ لا يتكرّر.

المدخلاتُ قائمةُ قواميسَ من ``UsageDaily`` (سطرٌ لكلِّ بطاقةٍ في يومٍ)، والدوالُ خالصةٌ:
لا قاعدةَ ولا ساعةَ ولا عشوائية — ``now`` يُمرَّرُ إليها، وكلُّ خاتمٍ زمنيٍّ يخرجُ نصّاً
جاهزاً للـ JSON.
"""
from __future__ import annotations

import datetime as dt
import math
from statistics import mean
from typing import Any

# المتجهاتُ الموزونةُ مرتّبةٌ اسمياً: العمودُ الأولُ في الردِّ هو الأولُ في الأوزانِ،
# والشاشةُ تعرضُ Names[i] مع weights[i] بلا أن تعرفَ كيف حُسبا.
FEATURES = ("activeDays", "coverage", "daysSinceLast", "bytesPerActiveDay",
            "sessionsPerActiveDay", "activityTrend", "longestGap")

# العمرُ الزمنيُّ للبطاقةِ يُعرَضُ ولا يوزَنُ: كلُّ بطاقةٍ تكبرُ يوماً كلَّ يوم، فأيُّ
# وزنٍ عليها يزيحُ احتمالَ الكلِّ في اتجاهٍ واحدٍ معَ بقاءِ ترتيبِهم كما هو — تدريبٌ
# على مقاطعَ قديمةٍ وتطبيقٌ على مقطعٍ متأخّر، والفرقُ بينهما ليس علامةً على انقطاعٍ بل
# على تقويمٍ مضى. مقياسُ الانزلاقِ نفسِه يُمتَحَنُ في tests/test_churn.py.
DESCRIPTIVE = ("tenureDays",)

# نطاقاتُ الخطورةِ ثابتةُ الحدودِ معلنّةٌ في الرد: من يقرأُ اللوحةَ لا يخترعُ «مرتفع»
# في رأسِه، والاختبارُ يقيسُ على الحدودِ نفسِها.
RISK_BANDS = (("high", 0.7), ("watch", 0.4), ("ok", 0.0))

_EPOCHS = 240
_LEARNING_RATE = 0.4
_L2 = 1e-3
_Z_CLIP = 8.0


# ---------------------------------------------------------------- تسميةٌ وميزات


def _index(rows: list[dict]) -> dict[Any, dict[dt.date, tuple[int, int, int]]]:
    """سطورُ `UsageDaily` معقودةٌ ببطاقتِها: تاريخٌ → (ثوانٍ، بايتاتٌ، جلسات)."""
    out: dict[Any, dict[dt.date, tuple[int, int, int]]] = {}
    for row in rows:
        day = _date_only(row.get("day"))
        if day is None:
            continue
        card = row.get("client_id")
        seconds = int(row.get("online_seconds") or 0)
        raw_bytes = row.get("bytes")
        if raw_bytes is None:
            raw_bytes = int(row.get("bytes_in") or 0) + int(row.get("bytes_out") or 0)
        sessions = int(row.get("sessions") or 0)
        slot = out.setdefault(card, {})
        prev = slot.get(day, (0, 0, 0))
        slot[day] = (prev[0] + seconds, prev[1] + int(raw_bytes or 0), prev[2] + sessions)
    return out


def _features(index: dict[dt.date, tuple[int, int, int]], cutoff: dt.date,
              observation_days: int) -> dict[str, float] | None:
    """ما كان النموذجُ يراهُ لو وقفَ عندَ هذا المقطعِ الزمنيّ — لا ثانيةً بعدَه.

    النافذةُ مغلقةُ الطرفَينِ [cutoff-obs+1, cutoff]، لكنَّ الصمتَ داخلَها لا يُترجَمُ
    أصفاراً مخترعة: بطاقةٌ لم تظهرْ في النافذةِ كلِّها ميزاتُها من تاريخِها قبلَها،
    وإلا صارَ أغلبُ ما في العيّنةِ من صفرٍ لا من قياس — والانقطاعيُّ الأصدقُ هو
    بالضبطِ ذلكَ الذي لا يملكُ نافذةً نشطةً يُحسَبُ منها متوسطُه.

    يومٌ «نشطٌ» هو ما كانت فيهِ ثانيةٌ أو جلسةٌ: سطرُ التلخيصِ بصفرَينِ لا أثرَ له،
    والتعريفُ نفسُه الذي تحكمُ بهِ التسميةُ في `_is_quiet` — تعريفانِ مختلفانِ للنشاطِ
    في ملفٍ واحدٍ يعنيانِ أنَّ الصامتَ نشطٌ في الميزاتِ وصامتٌ في التسمية.
    """
    seen = {d for d, v in index.items() if v[0] > 0 or v[2] > 0}
    past = sorted(d for d in seen if d <= cutoff)
    if not past:
        return None

    start = cutoff - dt.timedelta(days=observation_days - 1)
    active = [d for d in past if d >= start]
    third = max(1, observation_days // 3)
    recent_from = cutoff - dt.timedelta(days=third - 1)

    def seconds_of(days: list[dt.date]) -> int:
        return sum(index[d][0] for d in days)

    recent_mean = seconds_of([d for d in active if d >= recent_from]) / third
    if active:
        prior_mean = seconds_of([d for d in active if d < recent_from]) / max(1, observation_days - third)
    else:
        prior_mean = seconds_of(past) / len(past)

    trend = 0.0
    if recent_mean + prior_mean > 0:
        trend = 1.0 if prior_mean <= 0 else max(
            -1.0, min(1.0, (recent_mean - prior_mean) / (recent_mean + prior_mean)))

    gap_run = longest_run = 0
    cursor = start
    while cursor <= cutoff:
        if cursor in seen:
            gap_run = 0
        else:
            gap_run += 1
            longest_run = max(longest_run, gap_run)
        cursor += dt.timedelta(days=1)

    basis = active or past
    return {
        "activeDays": float(len(active)),
        "coverage": len(active) / observation_days,
        "daysSinceLast": float((cutoff - past[-1]).days),
        "tenureDays": float((cutoff - past[0]).days),
        "bytesPerActiveDay": sum(index[d][1] for d in basis) / len(basis),
        "sessionsPerActiveDay": sum(index[d][2] for d in basis) / len(basis),
        "activityTrend": trend,
        "longestGap": float(longest_run),
    }


def _is_quiet(index: dict[dt.date, tuple[int, int, int]], cutoff: dt.date,
              label_days: int) -> bool:
    """التسميةُ وحدها: لا ثانيةٌ ولا جلسةٌ في نافذةِ الحكمِ بعدَ المقطع."""
    until = cutoff + dt.timedelta(days=label_days)
    return not any(d > cutoff and d <= until and (v[0] > 0 or v[2] > 0)
                   for d, v in index.items())


# ------------------------------------------------------------------ انقسامٌ زمنيّ


def split(samples: list[dict], train_share: float) -> tuple[list[dict], list[dict], dict]:
    """حدٌّ زمنيٌّ واحدٌ يفصلُ ما تعلّمَ منهُ عمّا قِيسَ عليهِ.

    الفاصلُ قيمةُ مقطعٍ لا فهرسُ سطر: لو قُطِعَ بالنصفِ العدديِّ لتوزّعتْ مقاطعُ
    اليومِ الواحدِ على الطرفينِ فتعلّمَ النموذجُ نصفَ ما يُفترَضُ أن يُقيَمَ عليهِ.
    """
    if not samples:
        return [], [], {"splitAt": None, "train": 0, "test": 0}
    cutoffs = sorted({s["cutoff"] for s in samples})
    at = cutoffs[max(0, min(len(cutoffs) - 1, int(round(len(cutoffs) * train_share)) - 1))]
    train = [s for s in samples if s["cutoff"] <= at]
    test = [s for s in samples if s["cutoff"] > at]
    return train, test, {
        "splitAt": _stamp(at),
        "temporal": True,
        "trainFrom": _stamp(min(s["cutoff"] for s in train)) if train else None,
        "trainTo": _stamp(max(s["cutoff"] for s in train)) if train else None,
        "testFrom": _stamp(min(s["cutoff"] for s in test)) if test else None,
        "testTo": _stamp(max(s["cutoff"] for s in test)) if test else None,
        "train": len(train),
        "test": len(test),
    }


# ------------------------------------------------------------- انحدارٌ لوجستيّ


def _sigmoid(x: float) -> float:
    if x >= 35.0:
        return 1.0
    if x <= -35.0:
        return 0.0
    return 1.0 / (1.0 + math.exp(-x))


def standardize(vectors: list[list[float]]) -> tuple[list[float], list[float]]:
    """متوسّطُ التدريبِ وانحرافُه وحدهما: انحرافُ الصفرِ يصبحُ واحداً لا قسمةً عليه."""
    if not vectors:
        return [], []
    n = len(vectors[0])
    centre = [mean(v[j] for v in vectors) for j in range(n)]
    spread = []
    for j in range(n):
        var = sum((v[j] - centre[j]) ** 2 for v in vectors) / len(vectors)
        spread.append(var ** 0.5 if var > 0 else 1.0)
    return centre, spread


def apply_scale(vectors: list[list[float]], centre: list[float],
                spread: list[float]) -> list[list[float]]:
    """تطبيعٌ بمتوسّطِ التدريبِ وانحرافِه، مقصوصٌ عند ±_Z_CLIP.

    بطاقةٌ تمرّرُ في يومٍ ما يمرّرُ نصفُ السكّانِ في شهرٍ تخرجُ عن كلِّ ما رأهُ
    النموذجُ؛ بلا سقفٍ يصيرُ المتجهُ أثقلَ من الدليلِ نفسِه ويُقرّبُ الاحتمالَ من
    الواحدِ بلا سببٍ. السقفُ معلنٌ في `model.hyper.zClip` لا مخفيٌّ في سطرٍ حسابيّ.
    """
    return [[min(max((v[j] - centre[j]) / spread[j], -_Z_CLIP), _Z_CLIP)
             for j in range(len(centre))] for v in vectors]


def _scale_row(feats: dict[str, float], centre: list[float], spread: list[float]) -> list[float]:
    return apply_scale([[float(feats[name]) for name in FEATURES]], centre, spread)[0]


def fit(z: list[list[float]], labels: list[int], *, epochs: int = _EPOCHS,
        lr: float = _LEARNING_RATE, l2: float = _L2) -> dict[str, Any]:
    """نزولٌ تدرّجيٌّ كاملُ الدفعةٍ بأوزانٍ صفرٍ ابتدائياً: بلا بذرةٍ لا رقمٌ يتغيّر."""
    n = len(z)
    dim = len(z[0]) if n else 0
    weights = [0.0] * dim
    bias = 0.0
    loss = 0.0
    for _ in range(epochs):
        grad_w = [0.0] * dim
        grad_b = 0.0
        for i in range(n):
            xi = z[i]
            p = _sigmoid(bias + sum(weights[j] * xi[j] for j in range(dim)))
            error = p - labels[i]
            for j in range(dim):
                grad_w[j] += error * xi[j]
            grad_b += error
        for j in range(dim):
            weights[j] -= lr * (grad_w[j] / n + l2 * weights[j])
        bias -= lr * grad_b / n

    eps = 1e-12
    if n:
        loss = -mean(
            labels[i] * math.log(max(probability_of(weights, bias, z[i]), eps))
            + (1 - labels[i]) * math.log(max(1 - probability_of(weights, bias, z[i]), eps))
            for i in range(n))
    return {"weights": weights, "bias": bias, "epochs": epochs, "learningRate": lr,
            "l2": l2, "loss": round(loss, 5), "intercept": round(bias, 4),
            "coefficients": [round(w, 4) for w in weights]}


def probability_of(weights: list[float], bias: float, z_row: list[float]) -> float:
    return _sigmoid(bias + sum(w * v for w, v in zip(weights, z_row)))


def probability(model: dict[str, Any], z_row: list[float]) -> float:
    return probability_of(model["weights"], model["bias"], z_row)


# ------------------------------------------------------------------- مقاييسُ معلنة


def auc(labels: list[int], scores: list[float]) -> float | None:
    """منطقةُ ROC بالرتبِ المتوسّطةِ للتساويات — لا بنقطةٍ واحدةٍ على منحنًى مرسومٍ يدوياً.

    الصفرتانِ ليستا رقمَينِ واحدَين: لا حالاتِ موجبةَ في العيّنةِ غيرُ ما لا حالاتِ
    سالبة، وواحدةٌ منهما تعني «لا دليل» لا «أداءٌ صفر»، ومن يقرأُ 0.0 يطفئُ شيئاً حيّاً.
    """
    positives = sum(1 for y in labels if y == 1)
    negatives = len(labels) - positives
    if not positives or not negatives:
        return None
    order = sorted(range(len(scores)), key=lambda i: scores[i])
    ranks = [0.0] * len(scores)
    i = 0
    while i < len(order):
        j = i
        while j + 1 < len(order) and scores[order[j + 1]] == scores[order[i]]:
            j += 1
        average = (i + j) / 2.0 + 1.0
        for k in range(i, j + 1):
            ranks[order[k]] = average
        i = j + 1
    rank_sum = sum(ranks[i] for i in range(len(labels)) if labels[i] == 1)
    return round((rank_sum - positives * (positives + 1) / 2.0) / (positives * negatives), 4)


def average_precision(labels: list[int], scores: list[float]) -> float | None:
    """المساحةُ تحتَ منحنىِ الدقّةِ/الاسترجاعِ — المقياسُ الذي لا يكذبُ على قاعدةٍ نادرةِ الانقطاع."""
    positives = sum(1 for y in labels if y == 1)
    if not positives:
        return None
    order = sorted(range(len(labels)), key=lambda i: -scores[i])
    found = 0
    total = 0.0
    for rank, i in enumerate(order, start=1):
        if labels[i] == 1:
            found += 1
            total += found / rank
    return round(total / positives, 4)


def score_metrics(labels: list[int], scores: list[float], threshold: float) -> dict[str, Any]:
    tp = fp = fn = tn = 0
    for y, p in zip(labels, scores):
        hit = p >= threshold
        if hit and y == 1:
            tp += 1
        elif hit:
            fp += 1
        elif y == 1:
            fn += 1
        else:
            tn += 1
    precision = tp / (tp + fp) if tp + fp else None
    recall = tp / (tp + fn) if tp + fn else None
    if precision is None or recall is None or precision + recall == 0:
        f1 = 0.0 if precision is not None and recall is not None else None
    else:
        f1 = 2 * precision * recall / (precision + recall)
    n = len(labels)
    return {
        "n": n,
        "threshold": round(threshold, 3),
        "baseRate": round(sum(labels) / n, 4) if n else None,
        "confusion": {"tp": tp, "fp": fp, "fn": fn, "tn": tn},
        "accuracy": round((tp + tn) / n, 4) if n else None,
        "precision": round(precision, 4) if precision is not None else None,
        "recall": round(recall, 4) if recall is not None else None,
        "f1": round(f1, 4) if f1 is not None else None,
        "auc": auc(labels, scores),
        "averagePrecision": average_precision(labels, scores),
        "brier": round(mean((p - y) ** 2 for p, y in zip(scores, labels)), 4) if n else None,
        "meanPredicted": round(mean(scores), 4) if n else None,
        "calibration": _calibration(labels, scores),
    }


def _calibration(labels: list[int], scores: list[float], bins: int = 4) -> list[dict[str, Any]]:
    """هل «٧٠٪» تعني سبعةً من عشرةٍ فعلاً؟ أرباعُ التنبّؤِ مقابلَ واقعِها في المقاطعِ المتأخّرة."""
    if not labels:
        return []
    order = sorted(range(len(scores)), key=lambda i: scores[i])
    n = len(order)
    out = []
    for b in range(bins):
        lo, hi = n * b // bins, n * (b + 1) // bins
        if hi <= lo:
            continue
        group = order[lo:hi]
        out.append({"n": len(group),
                    "predicted": round(mean(scores[i] for i in group), 4),
                    "observed": round(mean(labels[i] for i in group), 4)})
    return out


def band(p: float | None) -> str:
    if p is None:
        return "unknown"
    for name, floor in RISK_BANDS:
        if p >= floor:
            return name
    return "ok"


# ----------------------------------------------------------------------- تجميعٌ


def vectorize(samples: list[dict]) -> list[list[float]]:
    return [[float(s["features"][name]) for name in FEATURES] for s in samples]


def analyze(rows: list[dict], *, now: dt.datetime | None = None,
            observation_days: int = 60, label_days: int = 30, stride_days: int = 7,
            train_share: float = 0.7, threshold: float = 0.5,
            min_history_days: int = 3, score_only: Any = None,
            limit: int = 100) -> dict[str, Any]:
    """التحليلُ كلُّه في دالةٍ واحدةٍ خالصة: نموذجٌ ومقاييسُه ودرجاتٌ على نفسِ الأوزان.

    نقطةُ نهايةٍ تعرضُ المقاييسَ وأخرى تعرضُ الدرجاتِ لا يجوزُ أن تُنتِجَ رقمَينِ
    مختلفَينِ بقراءةِ البياناتِ نفسِها، فالاختلافُ يظهرُ في لوحةٍ واحدةٍ ويختفي في
    أخرى. النموذجُ المُعلَنُ هو النموذجُ الذي درّجَ البطاقاتِ المعروضةِ تحتَه، لا
    نسخةٌ أُعيدَ تدريبُها بطريقِ الصدفة.
    """
    now = now or dt.datetime.now()
    index = _index(rows)
    out: dict[str, Any] = {
        "status": "no_data",
        "reason": None,
        "asOf": None,
        "windows": {"observationDays": observation_days, "labelDays": label_days,
                    "strideDays": stride_days, "historyDays": None,
                    "minHistoryDays": min_history_days},
        "split": {}, "counts": {}, "baseRate": {}, "metrics": {}, "reference": {},
        "features": list(FEATURES), "descriptive": list(DESCRIPTIVE),
        "bands": {}, "scores": [],
        "model": {}, "warnings": [],
    }

    seen_days = sorted({d for card in index.values() for d, v in card.items() if v[0] > 0 or v[2] > 0})
    if not seen_days:
        out["reason"] = ("لا سطورَ تلخيصٍ فيها نشاطٌ على هذهِ النافذةِ وهذا النطاقِ — "
                         "النموذجُ لا يُدرَّبُ على فراغٍ، والفرقُ بينَ «لا انقطاعَ» و«لا بياناتٍ» "
                         "قرارٌ تشغيليّ لا صدفةٌ رقميّة")
        return out

    horizon = min(now.date(), seen_days[-1])
    out["asOf"] = _stamp(horizon)
    earliest_cutoff = seen_days[0] + dt.timedelta(days=observation_days - 1)
    latest_cutoff = horizon - dt.timedelta(days=label_days)
    cutoffs: list[dt.date] = []
    cursor = latest_cutoff
    while cursor >= earliest_cutoff:
        cutoffs.append(cursor)
        cursor -= dt.timedelta(days=stride_days)
    cutoffs.reverse()

    samples: list[dict] = []
    for card, days in index.items():
        for cutoff in cutoffs:
            feats = _features(days, cutoff, observation_days)
            if feats is None or _history_days(days, cutoff) < min_history_days:
                continue
            samples.append({"clientId": card, "cutoff": cutoff,
                            "features": feats, "label": 1 if _is_quiet(days, cutoff, label_days) else 0})

    train, test, meta = split(samples, train_share)
    out["split"] = meta
    out["windows"]["historyDays"] = (horizon - seen_days[0]).days + 1
    out["counts"] = {
        "clients": len(index), "samples": len(samples),
        "train": len(train), "test": len(test),
        "cutoffs": len(cutoffs),
        "churned": sum(s["label"] for s in samples),
    }
    out["baseRate"] = {
        "train": round(mean([s["label"] for s in train]), 4) if train else None,
        "test": round(mean([s["label"] for s in test]), 4) if test else None,
    }

    if len(samples) < max(20, min_history_days * 2):
        out["status"] = "too_few_samples"
        out["reason"] = (f"عيّنةٌ من {len(samples)} مقطعاً لا تكفي تدريباً مُعلناً: وسّعِ المدّةَ "
                         "أو قلّلِ الخطوَ الزمنيَّ أو فعّلْ بناءَ التلخيصِ اليوميّ")
        return out
    if not train or not test:
        out["status"] = "too_few_cutoffs"
        out["reason"] = ("كلُّ المقاطعِ استقرّتْ في طرفٍ واحدٍ من الفاصلِ الزمنيّ: لا مقطعينِ "
                         "متتابعينِ يمكنُ أن يُعلّمَ أحدهما ويُقاسَ عليهِ الآخر")
        return out

    centre, spread = standardize(vectorize(train))
    labels = [s["label"] for s in train]
    if len(set(labels)) == 1:
        out["status"] = "single_class"
        out["reason"] = ("ما يُعلَّمُ منهُ النموذجُ كلُّهُ حالةٌ واحدةٌ: لا بطاقةً انقطعتْ ولا بطاقةً "
                         "بقيتْ في المقاطعِ القديمةِ — لا وزنَ يُبنى على مثالٍ واحد، والمقياسُ هنا "
                         "ليس «لا انقطاعَ في الشبكةِ» بل «لا دليلٍ بعدُ»")
        return out

    model = fit(apply_scale(vectorize(train), centre, spread), labels)
    out["model"] = {
        "kind": "logistic_regression_full_batch",
        "hyper": {"epochs": model["epochs"], "learningRate": model["learningRate"],
                  "l2": model["l2"], "zClip": _Z_CLIP, "initWeights": "zero",
                  "shuffle": False, "randomSeed": None},
        "loss": model["loss"], "intercept": model["intercept"],
        "scale": [{"name": name, "mean": round(centre[j], 4), "std": round(spread[j], 4)}
                  for j, name in enumerate(FEATURES)],
        "weights": [{"name": name, "coefficient": model["coefficients"][j],
                     "direction": "churn_up" if model["coefficients"][j] > 0
                     else "churn_down" if model["coefficients"][j] < 0 else "neutral"}
                    for j, name in enumerate(FEATURES)],
    }

    train_scores = [probability(model, z) for z in apply_scale(vectorize(train), centre, spread)]
    test_scores = [probability(model, z) for z in apply_scale(vectorize(test), centre, spread)]
    out["metrics"] = {
        "train": score_metrics(labels, train_scores, threshold),
        "test": score_metrics([s["label"] for s in test], test_scores, threshold),
    }
    test_labels = [s["label"] for s in test]
    out["reference"] = {
        "daysSinceLastAlone": {
            "auc": auc(test_labels, [float(s["features"]["daysSinceLast"]) for s in test]),
            "note": "لا وزنَ ولا تدريب: أيُّ بطاقةٍ أطولُ صمتاً تُعدُّ أعلى خطراً فقط",
        },
        "majorityClass": {
            "accuracy": round(max(sum(test_labels), len(test_labels) - sum(test_labels)) / len(test_labels), 4),
            "note": "تنبّؤٌ ثابتٌ «يبقى» أو «ينقطعُ» لكلِّ البطاقاتِ في المقاطعِ المُقاسِ عليها",
        },
    }

    scored, visible = _score_now(index, model, centre, spread, horizon=horizon,
                                 observation_days=observation_days, threshold=threshold,
                                 min_history_days=min_history_days, score_only=score_only)
    out["scores"] = visible[:limit]
    out["bands"] = {name: sum(1 for s in scored if s["risk"] == name) for name, _ in RISK_BANDS}
    out["bands"]["scored"] = len(scored)
    out["bands"]["unscored"] = len(index) - len(scored)
    out["status"] = "fitted"
    out["reason"] = None

    if len(cutoffs) < 3:
        out["warnings"].append("مقطعانِ زمنيّانِ لا غيرُ في المدّةِ المطلوبَةِ: الفاصلُ الزمنيُّ "
                               "هشٌّ — وسّعِ المدّةَ أو قلّلِ الخطوَ")
    if out["bands"]["unscored"]:
        out["warnings"].append(f"{out['bands']['unscored']} بطاقةً بلا {min_history_days} أيامٍ نشطةٍ "
                               "قبلَ المقطعِ الأخيرِ — لا تاريخَ يُقارَنُ بهِ فلم تُدرَّج، وهذا لا يعني "
                               "بقاءَها")
    # المرجعُ المعلنُ ليس زينةً في الردّ: نموذجٌ لا يتقدّمُ على «أطولُ صمتٍ أعلى خطراً»
    # وحدها لا يستحقُ وزناً مُدرَّباً، وخيارُ المشغّلِ أن يقرأَ المرجعَ لا النموذج.
    model_auc = out["metrics"]["test"].get("auc")
    ref_auc = out["reference"]["daysSinceLastAlone"]["auc"]
    if model_auc is not None and ref_auc is not None and model_auc < ref_auc:
        out["warnings"].append(
            f"منطقةُ ROC للنموذجِ {model_auc:.3f} أدنى من المرجعِ الساذجِ {ref_auc:.3f} "
            "في المقاطعِ المُقاسِ عليها: الأوزانُ المدرَّبةُ لا تضيفُ ما يعرفهِ حسابُ الصمتِ "
            "وحدهُ — لا تُبنَ قراراتٌ على هذا النموذجِ قبلَ توسيعِ التدريب")
    return out


def _history_days(index: dict[dt.date, tuple[int, int, int]], cutoff: dt.date) -> int:
    """كم يوماً ظهرتْ فيهِ البطاقةُ قبلَ المقطعِ — لا كم يوماً بقيتْ في النافذةِ فقط.

    الحدُّ على أيّامِ النافذةِ يُقصي الصامتَ عن التدريبِ وعن الدرجاتِ معاً، فيغيبُ عن
    اللوحةِ كلُّ من انقطعَ فعلاً، وهو السؤالُ كلُّه.
    """
    return sum(1 for d, v in index.items() if d <= cutoff and (v[0] > 0 or v[2] > 0))


def _score_now(index: dict[Any, dict[dt.date, tuple[int, int, int]]], model: dict[str, Any],
               centre: list[float], spread: list[float], *, horizon: dt.date,
               observation_days: int, threshold: float, min_history_days: int,
               score_only: Any) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    """درجاتٌ على المقطعِ الأحدثِ كاملِ النظرِ — نافذةُ الحكمِ بعدَهُ لم تحدثْ بعدُ، فهي التنبّؤ.

    يُرجَعُ السكّانُ كلُّه وقائمةُ العرضِ معاً: التضييقُ ببطاقةٍ مرشّحُ شاشةٍ لا مرشّحُ
    قياس، ولو حُصِرَتِ النطاقاتُ في بطاقةٍ واحدةٍ لَقرأَ المشغّلُ «مرتفعٌ واحدٌ، صفرٌ
    خارجَ السكّانِ» في لوحةٍ فيها ثلاثونَ بطاقةً لم تُدرَّج لسببٍ لا علاقةَ له بطلبِه.
    """
    scored = []
    for card, days in index.items():
        feats = _features(days, horizon, observation_days)
        if feats is None or _history_days(days, horizon) < min_history_days:
            continue
        z = _scale_row(feats, centre, spread)
        score = model["bias"] + sum(w * v for w, v in zip(model["weights"], z))
        p = _sigmoid(score)
        # مساهمةُ كلِّ سمةٍ باللوغاريتمِ النسبيّ: ما دفعَ نحوَ الانقطاعِ أولاً، لا ما كان
        # أكبرَ رقمًا. سمةٌ ثابتةُ القيمةِ بينَ البطاقاتِ لا تُفسّرُ شيئاً ولو ضُخّمَ وزنُها.
        contributions = [(FEATURES[j], model["weights"][j] * z[j], feats[FEATURES[j]])
                         for j in range(len(FEATURES))]
        risky = sorted((c for c in contributions if c[1] > 0), key=lambda c: (-c[1], c[0]))
        evidence = risky[:3] or sorted(contributions, key=lambda c: -abs(c[1]))[:1]
        last_seen = [d for d, v in days.items() if d <= horizon and (v[0] > 0 or v[2] > 0)]
        scored.append({
            "clientId": card,
            "probability": round(p, 4),
            "logOdds": round(score, 3),
            "risk": band(p),
            "atRisk": p >= threshold,
            "threshold": round(threshold, 3),
            "silentDays": int(feats["daysSinceLast"]),
            "lastActiveAt": _stamp(max(last_seen) if last_seen else None),
            "features": {k: round(float(v), 4) for k, v in feats.items()},
            "reasons": [{"feature": name, "contribution": round(c, 4),
                         "value": round(float(v), 4), "text": _say(name, v, observation_days),
                         "direction": "risk_up" if c > 0 else "risk_down"}
                        for name, c, v in evidence],
        })
    scored.sort(key=lambda s: (-s["probability"], str(s["clientId"])))
    visible = scored if score_only is None else [s for s in scored if s["clientId"] == score_only]
    return scored, visible


def _say(name: str, value: float, observation_days: int) -> str:
    """الجملةُ التي تصلُ للمشغّلِ معَ الرقمِ لا بدلِه: «احتمالٌ ٨٢٪» وحدهُ لا يُقنِعُ أحداً."""
    if name == "daysSinceLast":
        return f"آخرُ ظهورٍ قبلَ {value:.0f} يوماً من أصلِ نافذةٍ {observation_days} يوماً"
    if name == "activeDays":
        return f"نشطَ {value:.0f} يوماً فقط في النافذةِ كلِّها"
    if name == "coverage":
        return f"حاضرٌ في {value * 100:.0f}٪ من أيّامِ النافذة"
    if name == "bytesPerActiveDay":
        return f"متوسّطُ ما يمرّرُ في يومِ النشاطِ {value / 1_073_741_824.0:.2f} غيغابايت"
    if name == "sessionsPerActiveDay":
        return f"{value:.1f} جلسةً في المتوسطِ لكلِّ يومٍ نشط"
    if name == "activityTrend":
        return ("منحنى الثواني في آخرِ ثلثٍ أعلى من أوّلِه بـ "
                f"{value:+.2f} على مقياسِ عادتهِ هو")
    return f"أطولُ صمتٍ متواصلٍ داخلَ النافذةِ {value:.0f} يوماً"


def _stamp(value: Any) -> str | None:
    if isinstance(value, dt.datetime):
        return value.isoformat(sep=" ")
    if isinstance(value, dt.date):
        return value.isoformat()
    if isinstance(value, str):
        return value
    return None


def _date_only(value: Any) -> dt.date | None:
    if isinstance(value, dt.datetime):
        return value.date()
    if isinstance(value, dt.date):
        return value
    if isinstance(value, str):
        # نقاطُ النهاية تمرّرُ نصّاً بعد `_iso` والاختباراتِ تمرّرُ كائناتٍ: مسارٌ
        # واحدٌ يقرأُ الشكلَينِ، وإلا صارت لوحةُ الدرجاتِ صفراً والاختبارُ أخضر.
        text = value.strip().replace("T", " ")
        if len(text) < 10:
            return None
        try:
            return dt.date.fromisoformat(text[:10])
        except ValueError:
            return None
    return None
