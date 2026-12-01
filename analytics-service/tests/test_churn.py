"""براهينُ نموذجِ الانقطاع (#125): تسميةٌ تُراجَع، وانقسامٌ زمنيٌّ لا عشوائيٌّ، ومقاييسُ تُعلَن.

الاختباراتُ على الأرقامِ اليدويةِ لا على «يبدو معقولاً»: AUC بحسابِ رتبٍ معلومٍ يدوياً،
وتكرارٌ حرفيٌّ للتشغيلِ الثاني، وتسريبٌ زمنيٌّ يُمنَعُ بتغييرِ المستقبلِ لا بتغييرِ الماضي،
وحالاتٌ أربعٌ غيرُ «fitted» تُرجِعُ سبباً عربياً بدلَ منحنًى أجملَ من لا شيء.
"""
from __future__ import annotations

import datetime as dt
import json
import random

import pymysql
import pytest
from fastapi.testclient import TestClient

from app import churn
from app.config import Settings
from app.main import State, app

TOKEN = "0123456789abcdef0123456789abcdef"
NOW = dt.datetime(2026, 12, 1, 8, 0)
START = NOW.date() - dt.timedelta(days=199)


def env(**over) -> dict[str, str]:
    base = {
        "ANALYTICS_INTERNAL_TOKEN": TOKEN,
        "ANALYTICS_DB_HOST": "127.0.0.1",
        "ANALYTICS_DB_PORT": "3307",
        "ANALYTICS_DB_USER": "analytics_ro",
        "ANALYTICS_DB_PASSWORD": "s3cr3t-not-shown",
        "ANALYTICS_DB_NAME": "isp_dev9",
    }
    base.update({k.upper(): str(v) for k, v in over.items()})
    return base


def panel(cards=range(1, 13), days=200, seed=7):
    """لوحةٌ ثابتة: بطاقةٌ كلَّ أربعٍ تنقطعُ بعدَ اليومِ المئةِ والعشرين، والباقي نشط."""
    rows = []
    for card in cards:
        rnd = random.Random(card * 31 + seed)
        gone = 120 if card % 4 == 0 else None
        for k in range(days):
            if gone is not None and k >= gone:
                continue
            if rnd.random() < (0.35 if k < 60 else 0.8):
                day = START + dt.timedelta(days=k)
                seconds = rnd.randint(600, 40000)
                rows.append({"client_id": card, "day": day,
                             "online_seconds": seconds,
                             "bytes": seconds * 4000, "bytes_out": 0,
                             "sessions": rnd.randint(1, 3)})
    rows.sort(key=lambda r: (r["day"], r["client_id"]))
    return rows


FIT = dict(observation_days=30, label_days=10, stride_days=10, train_share=0.7,
           threshold=0.5, min_history_days=3)


# ------------------------------------------------------------------ تسميةٌ وميزات


def test_label_is_observable_silence_not_a_column():
    index = {START + dt.timedelta(days=k): (100, 10, 1) for k in range(20)}
    cutoff = START + dt.timedelta(days=19)
    assert churn._is_quiet(index, cutoff, 10) is True          # لا سطرَ بعدَ المقطعِ أصلاً
    index[START + dt.timedelta(days=25)] = (60, 5, 1)
    assert churn._is_quiet(index, cutoff, 10) is False         # ظهورٌ داخلَ نافذةِ الحكمِ
    index[START + dt.timedelta(days=25)] = (0, 9, 0)
    assert churn._is_quiet(index, cutoff, 10) is True          # بايتاتٌ بلا ثانيةٍ ولا جلسةٍ صمتٌ


def test_features_never_look_past_the_cutoff():
    index = {START + dt.timedelta(days=k): (1000, 4_000_000, 1) for k in range(16)}
    cutoff = START + dt.timedelta(days=15)
    before = churn._features(index, cutoff, 30)
    leaked = dict(index)
    for k in range(16, 30):
        leaked[START + dt.timedelta(days=k)] = (999_999, 10**9, 9)
    assert churn._features(leaked, cutoff, 30) == before


def test_features_are_hand_computed_on_a_still_panel():
    index = {
        START + dt.timedelta(days=0): (3600, 3_600_000, 2),
        START + dt.timedelta(days=1): (0, 5_000_000, 0),        # صفرُ ثانيةٍ وصفرُ جلسةٍ: يومٌ صامتٌ
        START + dt.timedelta(days=5): (1800, 1_800_000, 1),
    }
    cutoff = START + dt.timedelta(days=5)
    feats = churn._features(index, cutoff, 6)
    assert feats["activeDays"] == 2.0
    assert feats["coverage"] == pytest.approx(2 / 6)
    assert feats["daysSinceLast"] == 0.0
    assert feats["tenureDays"] == 5.0
    assert feats["longestGap"] == 4.0                            # 1..4 أربعةُ أيّامٍ بلا أثرٍ (اليومُ صفرٌ)
    assert feats["bytesPerActiveDay"] == (3_600_000 + 1_800_000) / 2
    assert feats["sessionsPerActiveDay"] == 1.5
    assert -1.0 <= feats["activityTrend"] <= 1.0


def test_silent_window_falls_back_to_history_not_to_zeros():
    # بطاقةٌ انقطعتْ منذَ شهرٍ ونافذةُ النظرِ أسبوعانِ: صفرُ أيّامٍ نشطةٍ داخلَها،
    # ولو صارتْ كلُّ الميزاتِ أصفاراً لتساوتْ معَ بطاقةٍ لم تُنشَأ بعدُ.
    index = {START + dt.timedelta(days=k): (1000, 1000, 1) for k in range(3)}
    cutoff = START + dt.timedelta(days=30)
    feats = churn._features(index, cutoff, 14)
    assert feats["activeDays"] == 0.0
    assert feats["daysSinceLast"] == 28.0
    assert feats["tenureDays"] == 30.0
    assert feats["longestGap"] == 14.0
    assert feats["bytesPerActiveDay"] > 0
    assert feats["activityTrend"] == -1.0


def test_zero_bytes_row_is_not_a_signal_but_a_session_is():
    index = {START: (0, 0, 0), START + dt.timedelta(days=1): (0, 0, 1)}
    feats = churn._features(index, START + dt.timedelta(days=1), 3)
    assert feats["activeDays"] == 1.0                            # يومٌ بجلسةٍ فقطٍ يُعدُّ ظهوراً


# ------------------------------------------------------------------------ مقاييس


def test_auc_averages_tied_ranks():
    # رتبٌ يدويةٌ: 0.2→1، تساوِي 0.5 في المرتبتَينِ 2 و3 فمتوسّطُهما 2.5، 0.9→4.
    # مجموعُ رتبِ الموجبِ = 1 + 2.5 = 3.5، والموجبةُ 2 والسالبةُ 2 => (3.5-3)/4 = 0.125
    assert churn.auc([1, 0, 1, 0], [0.5, 0.5, 0.2, 0.9]) == 0.125


def test_auc_is_perfect_and_none_as_expected():
    assert churn.auc([1, 1, 0, 0], [0.9, 0.8, 0.3, 0.1]) == 1.0
    assert churn.auc([0, 0, 0], [0.1, 0.4, 0.2]) is None          # لا موجبةَ: لا دليل، لا صفر
    assert churn.auc([1, 1], [0.1, 0.9]) is None


def test_average_precision_is_the_area_under_the_pr_curve():
    # موجبٌ في المرتبةِ 1 (دقّةٌ 1/1) ثمَّ في 3 (دقّةٌ 2/3): المساحةُ = (1+0.6667)/2
    assert churn.average_precision([1, 0, 1], [0.9, 0.8, 0.1]) == pytest.approx(0.8333)
    assert churn.average_precision([0, 0], [0.5, 0.4]) is None


def test_confusion_and_brier_are_hand_checkable():
    m = churn.score_metrics([1, 1, 0, 0], [0.9, 0.4, 0.6, 0.2], 0.5)
    assert m["confusion"] == {"tp": 1, "fp": 1, "fn": 1, "tn": 1}
    assert m["accuracy"] == 0.5
    assert m["precision"] == 0.5 and m["recall"] == 0.5
    assert m["f1"] == pytest.approx(0.5)
    assert m["auc"] == 0.75                                       # رتبٌ: 1,2(تساوٍ),3,4 → 0.75
    assert m["brier"] == pytest.approx((0.01 + 0.36 + 0.36 + 0.04) / 4)
    assert m["baseRate"] == 0.5 and m["meanPredicted"] == 0.525


def test_metrics_separate_no_alarms_from_wrong_alarms():
    # لا إنذارَ فوقَ الحدِّ: الدقّةُ لا معنى لها (لا إنذارَ أصلاً ليُقاسَ صدقُه) بينما
    # الاسترجاعُ صفرٌ حقيقيٌّ — الموجبةُ فاتتْ. ومزجُهما في صفرٍ واحدٍ يُخفي عن
    # المشغّلِ أيَّ الحالتَينِ أمامَهُ، والفرقُ بينهما قرارٌ تشغيليّ.
    m = churn.score_metrics([1, 0, 0], [0.1, 0.2, 0.3], 0.5)
    assert m["precision"] is None and m["recall"] == 0.0
    assert m["f1"] is None
    assert m["confusion"] == {"tp": 0, "fp": 0, "fn": 1, "tn": 2}
    assert m["auc"] == 0.0                                         # الموجبةُ أدنى الدرجاتِ كلِّها


def test_calibration_bins_average_predictions_against_facts():
    labels = [0, 0, 1, 1]
    scores = [0.1, 0.2, 0.9, 0.8]
    bins = churn._calibration(labels, scores, bins=2)
    assert [b["n"] for b in bins] == [2, 2]
    assert bins[0] == {"n": 2, "predicted": 0.15, "observed": 0.0}
    assert bins[1] == {"n": 2, "predicted": 0.85, "observed": 1.0}


def test_bands_have_declared_edges():
    assert churn.band(0.70) == "high" and churn.band(0.6999) == "watch"
    assert churn.band(0.40) == "watch" and churn.band(0.3999) == "ok"
    assert churn.band(None) == "unknown"


# ---------------------------------------------------------------- انقسامٌ زمنيّ


def test_split_boundary_is_a_cutoff_value_not_a_row_index():
    samples = [{"clientId": c, "cutoff": START + dt.timedelta(days=k),
                "features": {}, "label": k % 2}
               for k in range(10) for c in range(2)]
    train, test, meta = churn.split(samples, 0.7)
    assert meta["temporal"] is True
    assert meta["trainTo"] == meta["splitAt"]
    assert min(test, key=lambda s: s["cutoff"])["cutoff"] > max(train, key=lambda s: s["cutoff"])["cutoff"]
    assert len(train) == 14 and len(test) == 6                     # سبعةُ مقاطعَ لا سطرٌ واحدٌ منها ناقص
    assert {s["cutoff"] for s in train}.isdisjoint({s["cutoff"] for s in test})


def test_temporal_split_does_not_train_on_the_same_cutoff_it_scores():
    train, test, _ = churn.split([{"clientId": 1, "cutoff": START, "features": {}, "label": 0},
                                  {"clientId": 2, "cutoff": START, "features": {}, "label": 1},
                                  {"clientId": 3, "cutoff": START + dt.timedelta(days=7),
                                   "features": {}, "label": 0}], 0.5)
    assert {s["cutoff"] for s in train}.isdisjoint({s["cutoff"] for s in test})
    assert len(train) == 2 and len(test) == 1


# ------------------------------------------------------------------- نموذجٌ يتكرّر


def test_two_runs_are_bit_identical():
    rows = panel()
    a = churn.analyze(rows, now=NOW, **FIT)
    b = churn.analyze(rows, now=NOW, **FIT)
    assert a["status"] == "fitted"
    assert json.dumps(a, sort_keys=True) == json.dumps(b, sort_keys=True)
    assert a["model"]["hyper"]["randomSeed"] is None
    assert a["model"]["hyper"]["shuffle"] is False


def test_scores_use_the_declared_model_not_a_second_fit():
    rows = panel()
    out = churn.analyze(rows, now=NOW, **FIT)
    centre = [s["mean"] for s in out["model"]["scale"]]
    spread = [s["std"] for s in out["model"]["scale"]]
    top = out["scores"][0]
    index = churn._index(rows)
    feats = churn._features(index[top["clientId"]], dt.date.fromisoformat(out["asOf"]),
                            FIT["observation_days"])
    z = churn._scale_row(feats, centre, spread)
    p = churn.probability_of([w["coefficient"] for w in out["model"]["weights"]],
                             out["model"]["intercept"], z)
    assert abs(p - top["probability"]) < 5e-4                      # الفرقُ تدويرُ المعاملاتِ لا نموذجٌ آخر


def test_scoring_honours_the_declared_z_clip():
    # بطاقةٌ قيمتُها في السمةِ الأولى أبعدُ بعشرةِ انحرافاتٍ من متوسطِ التدريبِ:
    # بلا سقفٍ يتضخّمُ اللوغاريتمُ النسبيُّ ويصيرُ الاحتمالُ واحداً بلا سببٍ يشرَحُه.
    centre, spread = [0.0] * len(churn.FEATURES), [1.0] * len(churn.FEATURES)
    feats = {name: 0.0 for name in churn.FEATURES}
    feats["daysSinceLast"] = 40.0
    feats["tenureDays"] = 400.0
    z = churn._scale_row(feats, centre, spread)
    assert max(abs(v) for v in z) == churn._Z_CLIP


def test_tenure_is_shown_but_never_weighted():
    rows = panel()
    out = churn.analyze(rows, now=NOW, **FIT)
    assert "tenureDays" not in out["features"]
    assert "tenureDays" in out["descriptive"]
    assert [w["name"] for w in out["model"]["weights"]] == list(churn.FEATURES)
    assert all("tenureDays" not in r["feature"] for s in out["scores"] for r in s["reasons"])


# ------------------------------------------------------------------ حالاتٌ مُعلَنة


def test_no_data_says_so_instead_of_fitting_nothing():
    out = churn.analyze([], now=NOW, **FIT)
    assert out["status"] == "no_data"
    assert "لا سطورَ تلخيص" in out["reason"]
    assert out["scores"] == [] and out["model"] == {}


def test_rows_of_only_zeros_are_no_data_too():
    rows = [{"client_id": 1, "day": START, "online_seconds": 0, "bytes": 0, "sessions": 0}]
    assert churn.analyze(rows, now=NOW, **FIT)["status"] == "no_data"


def test_tiny_population_refuses_to_publish_weights():
    out = churn.analyze(panel(cards=range(1, 2)), now=NOW, **FIT)
    assert out["status"] == "too_few_samples"
    assert "لا تكفي تدريباً" in out["reason"]


def test_single_cutoff_cannot_be_its_own_test():
    out = churn.analyze(panel(cards=range(1, 25)), now=NOW, observation_days=30,
                        label_days=10, stride_days=400, train_share=0.7, min_history_days=3)
    assert out["status"] == "too_few_cutoffs"
    assert out["counts"]["cutoffs"] == 1 and out["counts"]["test"] == 0
    assert "طرفٍ واحدٍ من الفاصلِ" in out["reason"]


def test_one_class_training_data_is_called_no_evidence():
    # لا بطاقةً انقطعتْ في أيِّ مقطعٍ: النموذجُ لا يُبنى، والعبارةُ «لا انقطاعَ في
    # الشبكةِ» كذبٌ على البياناتِ — الصحيحُ «لا دليلٍ بعدُ».
    rows = [{"client_id": card, "day": START + dt.timedelta(days=k),
             "online_seconds": 500, "bytes": 5000, "sessions": 1}
            for card in range(1, 21) for k in range(0, 200)]
    out = churn.analyze(rows, now=NOW, **FIT)
    assert out["status"] == "single_class"
    assert out["counts"]["churned"] == 0 and out["model"] == {}


def test_quiet_card_is_scored_not_dropped():
    # الصامتُ هو السؤالُ كلُّهُ: حدٌّ على أيّامِ النافذةِ كان يُقصيهِ من اللوحةِ ويتركُ
    # المشغّلَ يرى «لا خطرَ» حيثُ انقطعَ المشتركُ منذَ شهر.
    rows = panel()
    out = churn.analyze(rows, now=NOW, **FIT)
    assert out["bands"]["unscored"] == 0
    churners = {c for c in range(1, 13) if c % 4 == 0}
    assert churners <= {s["clientId"] for s in out["scores"]}


def test_score_only_narrows_scores_but_trains_on_everyone():
    rows = panel()
    full = churn.analyze(rows, now=NOW, **FIT)
    one = churn.analyze(rows, now=NOW, score_only=5, **FIT)
    assert [s["clientId"] for s in one["scores"]] == [5]
    assert one["counts"]["clients"] == full["counts"]["clients"]
    assert one["model"]["weights"] == full["model"]["weights"]
    assert one["scores"][0]["probability"] == \
        next(s["probability"] for s in full["scores"] if s["clientId"] == 5)
    # النطاقاتُ وصفٌ للسكّانِ لا للصفِّ المعروضِ: لو عُدَّ الثلاثونَ بطاقةً التي لم
    # تُطلَبُ كأنها «غيرُ مُدرَّجةٍ» لقرأَ المشغّلُ عيباً في البياناتِ سببُه طلبُه هو.
    assert one["bands"] == full["bands"]
    assert not [w for w in one["warnings"] if "بطاقةً بلا" in w]


def test_score_only_of_an_unknown_card_is_empty_not_zero_risk():
    out = churn.analyze(panel(), now=NOW, score_only=9999, **FIT)
    assert out["scores"] == []
    assert out["bands"]["scored"] == out["counts"]["clients"] - out["bands"]["unscored"]


def test_scores_carry_arabic_evidence_not_a_bare_number():
    out = churn.analyze(panel(), now=NOW, **FIT)
    top = out["scores"][0]
    assert top["reasons"] and all(len(r["text"]) > 12 for r in top["reasons"])
    assert any(r["direction"] == "risk_up" for r in top["reasons"])
    assert top["risk"] in {"high", "watch", "ok"}
    assert top["lastActiveAt"] is not None


def test_response_is_json_safe_without_a_default_encoder():
    out = churn.analyze(panel(), now=NOW, **FIT)
    json.dumps(out, ensure_ascii=False)                            # بلا default=: لا كائنَ وقتٍ في الردّ


def test_horizon_never_runs_into_the_future():
    rows = panel(days=200)
    out = churn.analyze(rows, now=NOW + dt.timedelta(days=500), **FIT)
    assert dt.date.fromisoformat(out["asOf"]) == START + dt.timedelta(days=199)


# ------------------------------------------------------------------ نقطتا الـ API


class FakeDb:
    def __init__(self, rows=None, error=None):
        self.rows = rows or []
        self.error = error
        self.statements: list[tuple[str, tuple]] = []
        self.truncated = False

    def rows_capped(self, sql, params=()):
        from app.db import assert_select_only
        self.statements.append((sql, tuple(params)))
        assert_select_only(sql)
        if self.error:
            raise self.error
        return list(self.rows), self.truncated


@pytest.fixture
def client():
    def build(rows=None, error=None, truncated=False):
        state = State(Settings.from_env(env()))
        db = FakeDb(rows, error)
        db.truncated = truncated
        state.db = db
        app.state.analytics = state
        return TestClient(app), db
    return build


def db_rows():
    return [{"client_id": r["client_id"], "day": r["day"],
             "online_seconds": r["online_seconds"], "bytes": r["bytes"],
             "sessions": r["sessions"]} for r in panel()]


H = {"x-analytics-token": TOKEN}


@pytest.mark.parametrize("path", ["/v1/churn/model", "/v1/churn/scores"])
def test_churn_routes_need_the_internal_token(client, path):
    http, _ = client(rows=db_rows())
    assert http.get(path).status_code == 401
    assert http.get(path, headers={"x-analytics-token": "nope"}).status_code == 401


@pytest.mark.parametrize("path", ["/v1/churn/model", "/v1/churn/scores"])
def test_churn_sql_is_select_only_and_scoped(client, path):
    http, db = client(rows=db_rows())
    r = http.get(f"{path}?days=200&branch_ids=3,4", headers=H)
    assert r.status_code == 200
    sql, params = db.statements[0]
    assert "FROM UsageDaily d" in sql
    assert "EXISTS (SELECT 1 FROM Clients c WHERE c.Id = d.ClientId" in sql
    assert params[-2:] == (3, 4)


def test_model_route_declares_metrics_not_scores(client):
    http, _ = client(rows=db_rows())
    data = http.get("/v1/churn/model?days=200&unrestricted=true", headers=H).json()["data"]
    assert data["status"] == "fitted"
    assert data["scoresIncluded"] is False
    assert "scores" not in data
    for key in ("auc", "precision", "recall", "confusion", "brier", "calibration"):
        assert key in data["metrics"]["test"]
    assert "daysSinceLastAlone" in data["reference"]
    assert "majorityClass" in data["reference"]
    assert data["split"]["temporal"] is True
    assert data["model"]["hyper"]["randomSeed"] is None


def test_scores_route_returns_ranked_cards_with_reasons(client):
    http, _ = client(rows=db_rows())
    body = http.get("/v1/churn/scores?days=200&unrestricted=true&limit=5", headers=H)
    data = body.json()["data"]
    assert body.json()["meta"]["readOnly"] is True and body.json()["meta"]["grain"] == "day"
    assert data["status"] == "fitted"
    assert len(data["scores"]) <= 5
    probs = [s["probability"] for s in data["scores"]]
    assert probs == sorted(probs, reverse=True)
    assert data["bands"]["scored"] == data["counts"]["clients"]


def test_client_id_scores_one_card_without_training_on_one_card(client):
    http, db = client(rows=db_rows())
    data = http.get("/v1/churn/scores?days=200&unrestricted=true&client_id=5",
                    headers=H).json()["data"]
    assert [s["clientId"] for s in data["scores"]] == [5]
    assert data["scoredClient"] == 5
    assert "d.ClientId = %s" not in db.statements[0][0]            # النموذجُ على السكّانِ لا على بطاقةٍ


def test_unknown_card_in_window_gives_a_reason_not_a_zero_probability(client):
    http, _ = client(rows=db_rows())
    data = http.get("/v1/churn/scores?days=200&unrestricted=true&client_id=999",
                    headers=H).json()["data"]
    assert data["scores"] == []
    assert "لا تاريخَ" in data["warning"]


def test_windows_that_cannot_fit_the_label_are_rejected_before_reading(client):
    http, db = client(rows=db_rows())
    r = http.get("/v1/churn/scores?days=30&observation_days=40&label_days=10", headers=H)
    assert r.status_code == 400 and "لا تتّسعُ" in r.json()["detail"]
    assert db.statements == []                                     # لا رحلةَ إلى القاعدةِ على طلبٍ ميت


def test_dead_database_gives_arabic_reason_not_an_empty_model(client):
    http, _ = client(error=pymysql.err.OperationalError(2003, "Can't connect (111)"))
    r = http.get("/v1/churn/scores?days=200", headers=H)
    assert r.status_code == 503 and "المنفذُ مرفوضٌ أو متأخر" in r.json()["detail"]


def test_truncation_is_announced_on_churn_routes(client):
    http, _ = client(rows=db_rows(), truncated=True)
    for path in ("/v1/churn/model", "/v1/churn/scores"):
        body = http.get(f"{path}?days=200&unrestricted=true", headers=H).json()
        assert body["data"]["truncated"] is True and body["meta"]["truncated"] is True


def test_empty_scope_scores_nothing_but_names_the_scope(client):
    http, db = client(rows=[])
    body = http.get("/v1/churn/scores?days=200&branch_ids=", headers=H)
    assert body.status_code == 200
    data = body.json()["data"]
    assert data["status"] == "no_data" and data["scores"] == []
    assert "1=0" in db.statements[0][0]
    assert data["scope"] == "بلا مركز مُسند"


def test_no_password_leaks_into_churn_payloads(client):
    http, _ = client(rows=db_rows())
    for path in ("/v1/churn/model", "/v1/churn/scores"):
        text = http.get(f"{path}?days=200&unrestricted=true", headers=H).text
        assert "s3cr3t" not in text
