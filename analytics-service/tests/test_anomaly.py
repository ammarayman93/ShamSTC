"""براهينُ كشفِ الشذوذِ (#124): أرقامٌ محسوبةٌ باليدِ قبلَ أيِّ قاعدة.

الاختبارُ لا يسألُ «هل رجعتْ رايات؟» بل «هل الرقمُ الصحيحُ رجع؟»: الوسيطُ وMAD
والكمّيّاتُ تُستخرَجُ باليدِ وتُطابَقُ نتيجةٌ نتيجة، ثم تُعادُ الحساباتُ نفسُها عبرَ
نقاطِ API على قاعدةٍ وهمية — لأنَّ كاشفاً صحيحاً فوقَ قراءةٍ خاطئةٍ لا يُنتجُ إلّا
أرقاماً واثقةً وهي كاذبة.
"""
from __future__ import annotations

import datetime as dt
import json
from decimal import Decimal

import pymysql
import pytest
from fastapi.testclient import TestClient

from app import anomaly
from app.config import Settings
from app.db import assert_select_only
from app.main import State, app

TOKEN = "0123456789abcdef0123456789abcdef"
NOW = dt.datetime(2026, 3, 1, 12, 0)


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


class FakeDb:
    """بديلُ قاعدةٍ يحفظُ ما طُلب ويُرجعُ ما أُعطي — والسقفُ والخطأُ قابلانِ للضبط."""

    def __init__(self, rows=None, error=None):
        self.rows = rows or []
        self.error = error
        self.statements: list[tuple[str, tuple]] = []
        self.truncated = False

    def rows_capped(self, sql, params=()):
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


H = {"x-analytics-token": TOKEN}


# ------------------------------------------------------------------ أساسٌ رقمي


def test_quantile_is_the_numpy_one():
    # البينيُّ الخطيُّ لا «أقربُ قيمة»: حدُّ الإنذارِ يجب ألّا يتحرّكَ بين إصدارَينِ
    # لمجرّدِ أن بدلَتِ المكتبةُ طريقةَ تقريبٍ واحدة.
    assert anomaly.quantile([1, 2, 3, 4], 0.5) == 2.5
    assert anomaly.quantile([10, 20, 30, 40], 0.25) == 17.5
    assert anomaly.quantile([], 0.9) == 0.0
    assert anomaly.quantile([7], 0.95) == 7.0
    assert anomaly.quantile([5, 1, 3], 0.5) == 3.0


def test_mad_is_not_moved_by_the_outlier_it_is_judging():
    assert anomaly.mad([1, 2, 3, 4, 5]) == 1.0
    assert anomaly.mad([]) == 0.0
    # يومٌ واحدٌ فيه تنزيلٌ ضخمٌ يرفعُ المتوسّطَ من 4 إلى 1253 والانحرافَ المعياريَّ
    # من 2 إلى 3306، ويبقي MAD على ما هو: الشذّاذُ يختفي داخلَ أساسِه حين يُبنى
    # الأساسُ على المتوسّطِ الحسابيِّ وحدَه.
    quiet, loud = [1, 2, 3, 4, 5, 6, 7], [1, 2, 3, 4, 5, 6, 7, 10_000]
    assert anomaly.mad(quiet) == anomaly.mad(loud) == 2.0
    assert anomaly.baseline(quiet)["std"] == 2.0
    assert anomaly.baseline(loud)["std"] > 3000.0


def test_baseline_fields_are_the_hand_numbers():
    b = anomaly.baseline([10, 20, 30, 40, 50, 60, 70, 80])
    assert b["n"] == 8
    assert b["median"] == 45.0 and b["mean"] == 45.0
    assert b["q1"] == 27.5 and b["q3"] == 62.5 and b["iqr"] == 35.0
    assert b["mad"] == 20.0 and b["p95"] == 76.5
    assert b["std"] == pytest.approx(22.913, abs=0.001)
    assert anomaly.baseline([])["n"] == 0


def test_robust_z_survives_a_zero_spread():
    # صفرٌ على صفرٍ لا يُنتجُ inf: تسعةُ أيّامٍ متطابقةٍ أساسٌ لا تشتّتَ له، والحكمُ
    # ينتقلُ عندَها إلى الوسِطِ والـ z الكلاسيكيّ لا إلى قسمةٍ مجهولةِ الناتج.
    assert anomaly._robust_z(9_000, 1_000, 0.0) == 0.0
    assert anomaly._robust_z(11, 3, 1) == pytest.approx(5.396, abs=0.001)


# --------------------------------------------------------------- شذوذُ الاستهلاك


def days(client_id: int, values: list[float]) -> list[dict]:
    first = dt.date(2026, 1, 1)
    return [{"client_id": client_id, "at": (first + dt.timedelta(days=i)).isoformat(),
             "bytes": float(v), "online_seconds": 3600, "sessions": 1}
            for i, v in enumerate(values)]


def test_nine_ordinary_days_and_one_spike_flag_only_the_spike():
    flags = anomaly.usage_anomalies(days(7, [1000] * 9 + [60_000]))
    assert len(flags) == 1
    flag = flags[0]
    assert flag["clientId"] == 7 and flag["at"] == "2026-01-10"
    assert flag["severity"] == "critical" and flag["baselineKind"] == "own"
    assert flag["ratioToMedian"] == 60.0
    # تاريخٌ مسطّحٌ يتركُ الـ MAD صفراً فيعجزُ القياسُ المتين، والـ z يقعُ على الحدِّ
    # بالحسابِ اليدويّ: (60000 − 6900) / 17700 = 3.0 بالضبط.
    assert flag["robustZ"] == 0.0 and flag["zScore"] == 3.0
    assert flag["methods"] == ["iqr", "zscore"]
    assert flag["baseline"]["median"] == 1000.0


def test_a_quiet_neighbour_adds_nothing_to_the_list():
    rows = days(7, [1000] * 9 + [60_000]) + days(8, [500] * 10)
    assert [f["clientId"] for f in anomaly.usage_anomalies(rows)] == [7]


def test_card_with_zero_history_says_so_instead_of_dividing_by_zero():
    flags = anomaly.usage_anomalies(days(8, [0] * 9 + [5_000]))
    assert len(flags) == 1
    assert flags[0]["ratioToMedian"] is None
    assert flags[0]["severity"] == "critical"
    assert "وسطيٍّ صفر" in flags[0]["why"]


def test_thin_history_is_judged_on_the_pooled_baseline_not_on_itself():
    rows = days(7, [1000] * 9) + days(8, [1000] * 9) + days(9, [1000, 1000, 100_000])
    flags = anomaly.usage_anomalies(rows, min_samples=8)
    assert [f["clientId"] for f in flags] == [9]
    assert flags[0]["baselineKind"] == "pooled"
    assert flags[0]["baseline"]["n"] == 3
    assert flags[0]["zScore"] == pytest.approx(4.472, abs=0.001)
    # نفسُ البطاقةِ بأساسٍ من أيّامِها الثلاثةِ وحدَها: الحدُّ العلويُّ 124750 فلا
    # إدانة. هذا هو سببُ الأثرِ المجمَّع، ولذلك يُعلَنُ في baselineKind لا يُكتَم.
    assert anomaly.usage_anomalies(rows, min_samples=3) == []


def test_a_steady_card_is_never_flagged():
    assert anomaly.usage_anomalies(days(7, [1000] * 12)) == []
    assert anomaly.usage_anomalies([]) == []


def test_thresholds_are_the_callers_and_they_change_the_verdict():
    rows = days(7, [1_000_000, 1_100_000, 900_000, 1_050_000, 950_000,
                    1_150_000, 880_000, 1_020_000, 980_000, 4_000_000])
    strict = anomaly.usage_anomalies(rows, zscore=9.0, iqr_mult=30.0,
                                     robust_z=30.0, spike_factor=50.0)
    default = anomaly.usage_anomalies(rows)
    loose = anomaly.usage_anomalies(rows, zscore=1.5, iqr_mult=0.5,
                                    robust_z=1.5, spike_factor=1.2)
    assert strict == []
    assert len(default) == 1 and default[0]["methods"] == ["iqr", "robust_z"]
    assert loose[0]["methods"] == ["iqr", "robust_z", "zscore"]


# -------------------------------------------------------------- شذوذُ الجلسات


def session(username, *, started, stopped=None, updated=..., seconds=...,
            bytes_=1000, client_id=1, nas="10.0.0.1", sid="acct-1"):
    """سطرُ radacct كما يصلُ من SQL: الإيقافُ صفرٌ أي أنَّ الجلسةَ ما تزالُ حيّة."""
    tail = stopped if stopped is not None else started
    return {"username": username, "started": started, "stopped": stopped,
            "updated": tail if updated is ... else updated,
            "is_open": stopped is None,
            "seconds": None if seconds is ... else seconds,
            "bytes": bytes_, "session_id": sid, "nas_ip": nas,
            "client_id": client_id, "unlisted": client_id is None}


def test_flap_needs_the_count_and_the_shortness_together():
    head = NOW - dt.timedelta(hours=6)
    short = [session("flapper", started=head + dt.timedelta(seconds=30 * i),
                     stopped=head + dt.timedelta(seconds=30 * i + 20), seconds=20)
             for i in range(12)]
    out = anomaly.session_anomalies(short, now=NOW)
    assert len(out["flap"]) == 1
    flag = out["flap"][0]
    assert flag["count"] == 12 and flag["severity"] == "warn"
    assert flag["from"] == "2026-03-01 06:00:00"
    assert flag["to"] == "2026-03-01 06:05:30"
    assert flag["bytes"] == 12_000 and flag["nasIps"] == ["10.0.0.1"]
    # جلسةٌ عاشت عشرةَ دقائقَ بينَهنّ ليست رفرفةً في تلكَ النافذة: العدُّ على
    # القصيراتِ وحدَهنّ، فلا يتحوّلُ مشتركٌ يستعملُ الشبكةِ إلى بطاقةٍ معطوبة.
    mixed = short + [session("flapper", started=NOW - dt.timedelta(hours=4),
                             stopped=NOW - dt.timedelta(hours=3), seconds=3600)]
    assert anomaly.session_anomalies(mixed, now=NOW)["flap"][0]["count"] == 12
    # إحدي عشرةَ جلسةً قصيرةً لا تُدان: الحدُّ اثنتا عشرة، والسقفُ لا يُجامِلُ الجار.
    assert anomaly.session_anomalies(short[:11], now=NOW)["flap"] == []


def test_stale_open_session_is_measured_to_its_last_beat_not_to_the_clock():
    rows = [session("staler", started=NOW - dt.timedelta(days=40), stopped=None,
                    updated=NOW - dt.timedelta(days=5), seconds=None, bytes_=0,
                    client_id=4)]
    out = anomaly.session_anomalies(rows, now=NOW)
    assert len(out["stale"]) == 1
    assert out["stale"][0]["openHours"] == 120.0
    assert out["stale"][0]["startedAt"] == "2026-01-20 12:00:00"
    assert out["stale"][0]["lastUpdateAt"] == "2026-02-24 12:00:00"
    # يومٌ واحدٌ من الصمتِ على جلسةٍ حيّةٍ ليس عطباً في المحاسب: الحدُّ ثلاثةَ أيامٍ
    # افتراضاً، واللوحةُ تراه لا تُخمّنه.
    fresh = [session("staler", started=NOW - dt.timedelta(days=6), stopped=None,
                     updated=NOW - dt.timedelta(days=1), seconds=None, client_id=4)]
    assert anomaly.session_anomalies(fresh, now=NOW)["stale"] == []


def test_ghost_without_a_card_is_named_not_dropped():
    rows = [session("nobody", started=NOW - dt.timedelta(hours=2),
                    stopped=NOW - dt.timedelta(hours=1), seconds=3600,
                    bytes_=5_000, client_id=None)]
    out = anomaly.session_anomalies(rows, now=NOW)
    assert len(out["ghost"]) == 1
    assert out["ghost"][0]["count"] == 1 and out["ghost"][0]["bytes"] == 5_000
    assert out["ghost"][0]["lastAt"] == "2026-03-01 10:00:00"


def test_spike_is_the_session_itself_not_the_day_sum():
    normal = [session("spiker", started=NOW - dt.timedelta(hours=i + 1),
                      stopped=NOW - dt.timedelta(hours=i), seconds=600,
                      bytes_=1_000) for i in range(5)]
    big = session("spiker", started=NOW - dt.timedelta(minutes=10), stopped=NOW,
                  seconds=600, bytes_=40_000, sid="acct-big")
    out = anomaly.session_anomalies(normal + [big], now=NOW)
    assert len(out["spike"]) == 1
    flag = out["spike"][0]
    assert flag["severity"] == "critical" and flag["baselineKind"] == "own"
    assert flag["ratioToMedian"] == 40.0 and flag["bytes"] == 40_000
    assert flag["sessionId"] == "acct-big"
    # اسمٌ ظهرَ مرّةً واحدةً لا تاريخَ له: يُقارَنُ بالمجموعِ فينزلُ إلى warn، لأنَّ
    # «مثلاُ عادتِه أربعينَ مرّة» على جلسةٍ واحدةٍ كذبةٌ إحصائيةٌ باسمِ الرقم.
    quiet = [session("other", started=NOW - dt.timedelta(hours=i + 1),
                     stopped=NOW - dt.timedelta(hours=i), seconds=600)
             for i in range(5)]
    lonely = anomaly.session_anomalies(
        quiet + [session("newcomer", started=NOW, stopped=NOW,
                         seconds=600, bytes_=40_000, client_id=12)], now=NOW)
    mine = [f for f in lonely["spike"] if f["username"] == "newcomer"]
    assert len(mine) == 1
    assert mine[0]["severity"] == "warn" and mine[0]["baselineKind"] == "pooled"


def test_realm_in_the_name_does_not_split_the_card():
    head = NOW - dt.timedelta(hours=6)
    rows = [session("almed@sham.net", started=head + dt.timedelta(seconds=30 * i),
                    stopped=head + dt.timedelta(seconds=30 * i + 20), seconds=20)
            for i in range(12)]
    rows.append(session("almed", started=NOW - dt.timedelta(hours=5),
                        stopped=NOW - dt.timedelta(hours=5, seconds=-20), seconds=20))
    out = anomaly.session_anomalies(rows, now=NOW)
    assert [f["username"] for f in out["flap"]] == ["almed"]
    assert out["flap"][0]["count"] == 13


def test_open_session_duration_counts_to_the_last_update_not_now():
    row = {"username": "x", "started": NOW - dt.timedelta(hours=10), "stopped": None,
           "updated": NOW - dt.timedelta(hours=1), "seconds": None, "bytes": 1}
    assert anomaly._duration(row) == 9 * 3600


def test_bare_strips_the_realm_as_dotnet_does():
    assert anomaly.bare("user@sham.net") == "user"
    assert anomaly.bare("user") == "user"
    assert anomaly.bare(None) == ""
    assert anomaly.bare("a@b@c") == "a"


def test_counts_and_flatten_agree_and_order_by_severity():
    head = NOW - dt.timedelta(hours=1)
    rows = [session("flapper", started=head + dt.timedelta(seconds=30 * i),
                    stopped=head + dt.timedelta(seconds=30 * i + 20), seconds=20)
            for i in range(12)]
    rows.append(session("nobody", started=NOW - dt.timedelta(days=9), stopped=None,
                        updated=NOW - dt.timedelta(days=4), seconds=None,
                        bytes_=45_000, client_id=None))
    out = anomaly.session_anomalies(rows, now=NOW)
    counts = anomaly.counts(out)
    assert counts["total"] == sum(counts[k] for k in ("flap", "stale", "spike", "ghost"))
    flat = anomaly.flatten([], out)
    assert len(flat) == counts["total"]
    ranks = [anomaly.SEVERITY_RANK[f["severity"]] for f in flat]
    assert ranks == sorted(ranks, reverse=True)


def test_flags_are_json_safe():
    # datetime في الردِّ ليس اختباراً فاشلاً بل 500 عند أولِ قارئٍ في المتصفّح.
    rows = [session("staler", started=NOW - dt.timedelta(days=9), stopped=None,
                    updated=NOW - dt.timedelta(days=4), seconds=None, client_id=3)]
    flags = anomaly.flatten([], anomaly.session_anomalies(rows, now=NOW))
    assert flags
    json.dumps(flags)
    for flag in flags:
        for key, value in flag.items():
            if key in ("at", "from", "to", "startedAt", "lastUpdateAt", "firstAt", "lastAt"):
                assert value is None or isinstance(value, str), key


# ------------------------------------------------------------ نقاطُ API للمسارَين


def daily_rows():
    rows = [{"client_id": 7, "day": dt.date(2026, 1, d), "online_seconds": 36_000,
             "bytes": Decimal(1_000_000), "sessions": Decimal(2)} for d in range(1, 10)]
    rows.append({"client_id": 7, "day": dt.date(2026, 1, 10), "online_seconds": 36_000,
                 "bytes": Decimal(60_000_000), "sessions": Decimal(2)})
    return rows


def session_rows(now: dt.datetime, *, short_for="flapper@sham.net", ghost="nobody"):
    head = now - dt.timedelta(hours=1)
    rows = [{"username": short_for, "started": head + dt.timedelta(seconds=25 * i),
             "stopped": head + dt.timedelta(seconds=45 + 25 * i),
             "updated": head + dt.timedelta(seconds=45 + 25 * i),
             "seconds": 20, "bytes": Decimal(1000), "session_id": f"s{i}",
             "nas_ip": "10.5.5.5", "client_id": 7} for i in range(12)]
    rows.append({"username": ghost, "started": now - dt.timedelta(hours=2),
                 "stopped": None, "updated": now - dt.timedelta(hours=2),
                 "seconds": None, "bytes": Decimal(9000), "session_id": "s-open",
                 "nas_ip": "10.5.5.5", "client_id": None})
    return rows


@pytest.mark.parametrize("path", ["/v1/anomalies/usage", "/v1/anomalies/sessions"])
def test_anomaly_routes_need_the_internal_token(client, path):
    http, _ = client()
    assert http.get(path).status_code == 401
    r = http.get(path, headers={"x-analytics-token": "wrong"})
    assert r.status_code == 401 and "توكنُ الخدمةِ الداخلية غيرُ مطابق" in r.json()["detail"]


def test_usage_route_flags_the_day_and_shows_what_it_used(client):
    http, db = client(rows=daily_rows())
    r = http.get("/v1/anomalies/usage?days=30&branch_ids=3", headers=H)
    assert r.status_code == 200
    body = r.json()
    assert body["ok"] is True and body["meta"]["readOnly"] is True
    data = body["data"]
    assert data["scope"] == "مراكز: 3"
    assert data["scanned"] == {"rows": 10, "clients": 1}
    assert data["counts"] == {"info": 0, "warn": 0, "critical": 1, "total": 1}
    assert data["flags"][0]["at"] == "2026-01-10"
    assert data["flags"][0]["bytes"] == 60_000_000.0
    assert data["thresholds"] == {"zscore": 3.0, "iqr": 1.5, "robustZ": 3.5,
                                  "minSamples": 8, "spikeFactor": 5.0}
    sql, params = db.statements[0]
    assert "FROM UsageDaily d" in sql and "GROUP BY d.ClientId, d.Day" in sql
    assert "c.Id = d.ClientId" in sql and "c.BranchId IN (%s)" in sql
    assert isinstance(params[0], dt.datetime) and params[-1] == 3


def test_usage_route_narrows_but_never_widens(client):
    http, db = client(rows=daily_rows())
    r = http.get("/v1/anomalies/usage?branch_ids=3&client_id=7", headers=H)
    assert r.status_code == 200
    sql, params = db.statements[0]
    assert "d.ClientId = %s" in sql and list(params[-2:]) == [3, 7] and "AND EXISTS" in sql

    http, db = client(rows=[])
    r = http.get("/v1/anomalies/usage?branch_ids=", headers=H)
    assert r.status_code == 200 and r.json()["data"]["flags"] == []
    assert "1=0" in db.statements[0][0]


def test_usage_route_guards_its_windows_and_echoes_its_squeeze(client):
    http, _ = client(rows=[])
    assert http.get("/v1/anomalies/usage?days=1", headers=H).status_code == 422
    assert http.get("/v1/anomalies/usage?days=400", headers=H).status_code == 422
    assert http.get("/v1/anomalies/usage?spike=1", headers=H).status_code == 422
    r = http.get("/v1/anomalies/usage?branch_ids=main", headers=H)
    assert r.status_code == 400 and "غيرُ رقمي" in r.json()["detail"]

    http, _ = client(rows=daily_rows())
    data = http.get("/v1/anomalies/usage?zscore=9&spike=50", headers=H).json()["data"]
    # أساسٌ مسطّحٌ يبقى الحدُّ الربيعيُّ شاهداً عليه وحدَه: الـ z لا يبلغُ تسعةً
    # والـ MAD صفر، فلو صمتَ الردُّ لما عرفتَ لأيِّ طريقةٍ رجعتَ بالرقم.
    assert data["flags"][0]["methods"] == ["iqr"]
    assert data["thresholds"]["zscore"] == 9.0


def test_sessions_route_reads_radacct_and_names_the_patterns(client):
    now = dt.datetime.now()
    http, db = client(rows=session_rows(now))
    r = http.get("/v1/anomalies/sessions?hours=48&branch_ids=1,4", headers=H)
    assert r.status_code == 200
    data = r.json()["data"]
    assert data["counts"]["flap"] == 1 and data["counts"]["ghost"] == 1
    assert data["scanned"] == {"sessions": 13, "names": 2}
    assert data["scope"] == "مراكز: 1,4"
    assert data["thresholds"]["flapCount"] == 12
    assert data["flags"][0]["severity"] == "warn"
    assert data["patterns"]["flap"][0]["nasIps"] == ["10.5.5.5"]
    sql, params = db.statements[0]
    assert "FROM radacct a" in sql
    assert "SUBSTRING_INDEX(a.username, '@', 1)" in sql
    assert "OR a.acctstoptime IS NULL" in sql
    assert "sc.Id = COALESCE(card.Id, other.Id)" in sql and "IN (%s,%s)" in sql
    assert list(params[-2:]) == [1, 4]


def test_sessions_route_announces_truncation_and_the_db_reason(client):
    now = dt.datetime.now()
    http, _ = client(rows=session_rows(now), truncated=True)
    data = http.get("/v1/anomalies/sessions", headers=H).json()["data"]
    assert data["truncated"] is True and "ANALYTICS_MAX_ROWS" in data["warning"]

    http, _ = client(error=pymysql.err.ProgrammingError(
        1146, "Table 'isp_dev9.radacct' doesn't exist"))
    r = http.get("/v1/anomalies/sessions", headers=H)
    assert r.status_code == 503 and "جدولٌ غيرُ موجودٍ على هذه القاعدة" in r.json()["detail"]

    http, _ = client(error=pymysql.err.OperationalError(2003, "Can't connect (111)"))
    r = http.get("/v1/anomalies/usage", headers=H)
    assert r.status_code == 503 and "المنفذُ مرفوضٌ أو متأخر" in r.json()["detail"]


def test_sessions_route_honours_limit_and_an_empty_scope(client):
    now = dt.datetime.now()
    rows = [{"username": f"u{i}", "started": now - dt.timedelta(days=40),
             "stopped": None, "updated": now - dt.timedelta(days=30),
             "seconds": None, "bytes": Decimal(10), "session_id": f"s{i}",
             "nas_ip": "10.0.0.1", "client_id": 9} for i in range(30)]
    http, _ = client(rows=rows)
    data = http.get("/v1/anomalies/sessions?limit=5", headers=H).json()["data"]
    assert len(data["flags"]) == 5 and data["counts"]["stale"] == 30
    assert len(data["patterns"]["stale"]) == 5

    http, db = client(rows=[])
    r = http.get("/v1/anomalies/sessions?branch_ids=", headers=H)
    assert r.status_code == 200
    assert all(v == [] for v in r.json()["data"]["patterns"].values())
    assert "1=0" in db.statements[0][0]


def test_anomaly_sql_is_select_only(client):
    # لا مسارٌ في الخدمةِ يَكتب، ولا حتى بالبارامترات: السائقُ الوهمي يرفضُ النصَّ
    # قبلَ المحرّك، فلو أخطأَ الكشفُ بنصٍّ جانبيٍّ لسقطَ هنا لا في قاعدةِ التطبيق.
    http, db = client(rows=[])
    http.get("/v1/anomalies/sessions?branch_ids=2", headers=H)
    http.get("/v1/anomalies/usage", headers=H)
    for sql, _params in db.statements:
        assert assert_select_only(sql) == sql
