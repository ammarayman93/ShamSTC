"""براهينُ خدمة التحليلات المصاحبة: ما يرفضه الحصنُ قبل ما يحسبَه المحرّك.

الاختباراتُ مقصودةٌ على الحدود لا على الأرقام: توكنٌ ناقصٌ يمنع الإقلاع، نصُّ
استعلامٍ يحمل كتابةً يُرفض قبل التنفيذ، نطاقٌ غيرُ رقمي يُرفض بصوتٍ مسموع،
وقاعدةٌ ميتةٌ تُرجع سبباً عربياً لا رسماً بيانياً فارغاً.
"""
from __future__ import annotations

import datetime as dt

import pymysql
import pytest
from fastapi.testclient import TestClient

from app import main as main_module
from app.config import ConfigError, Settings
from app.db import ReadOnlyViolation, assert_select_only
from app.main import State, app
from app.scope import Scope

TOKEN = "0123456789abcdef0123456789abcdef"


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


# ---------------------------------------------------------------- الإعدادات


def test_missing_token_refuses_boot():
    e = env()
    del e["ANALYTICS_INTERNAL_TOKEN"]
    with pytest.raises(ConfigError, match="ANALYTICS_INTERNAL_TOKEN"):
        Settings.from_env(e)


def test_short_token_refuses_boot():
    with pytest.raises(ConfigError, match="32"):
        Settings.from_env(env(analytics_internal_token="abc"))


def test_missing_db_user_refuses_boot():
    e = env()
    e["ANALYTICS_DB_USER"] = "  "
    with pytest.raises(ConfigError, match="ANALYTICS_DB_USER"):
        Settings.from_env(e)


@pytest.mark.parametrize("key,value", [
    ("ANALYTICS_DB_PORT", "0"),
    ("ANALYTICS_MAX_ROWS", "7"),
    ("ANALYTICS_QUERY_TIMEOUT_SEC", "nope"),
])
def test_int_guards(key, value):
    with pytest.raises(ConfigError):
        Settings.from_env(env(**{key: value}))


def test_redacted_dsn_hides_password():
    s = Settings.from_env(env())
    assert s.app_dsn.redacted() == "analytics_ro@127.0.0.1:3307/isp_dev9"
    assert "s3cr3t" not in repr(s)
    assert "s3cr3t" not in str(s)


def test_root_user_and_open_bind_warn():
    s = Settings.from_env(env(analytics_db_user="root", analytics_bind_host="0.0.0.0"))
    joined = " ".join(s.warnings())
    assert "analytics_ro" in joined and "الشبكة الداخلية" in joined
    assert Settings.from_env(env()).warnings() == []


# -------------------------------------------------------------- نصُّ الاستعلام


@pytest.mark.parametrize("sql", [
    "SELECT 1",
    "  select Day from UsageDaily ;",
    "WITH x AS (SELECT 1 AS a) SELECT a FROM x",
    "SHOW TABLES",
    "SELECT 'update me' AS s FROM T WHERE s = '-- not a comment'",
])
def test_select_like_passes(sql):
    assert assert_select_only(sql) == sql


@pytest.mark.parametrize("sql", [
    "UPDATE Clients SET Balance = 0",
    "DELETE FROM UsageHourly",
    "DROP TABLE Clients",
    "SELECT 1; INSERT INTO Audit VALUES (1)",
    "SELECT * FROM Clients INTO OUTFILE 'C:/tmp/x'",
    "SELECT 1 /* لا يحمي شيئاً */ ; DELETE FROM UsageDaily",
    "CALL some_proc()",
    "SET GLOBAL read_only = 0",
])
def test_writes_are_rejected(sql):
    with pytest.raises(ReadOnlyViolation):
        assert_select_only(sql)


def test_comment_text_is_not_a_write():
    # الشرحُ داخل التعليق لا يُنفَّذ، رفضُهُ يعني أن كل تعليقٍ عربيٍّ فيه «حدّث»
    # يُسقط اللوحة — فالسيفُ على ما يقرأه المحرّك لا على ما يقرؤه المبرمج.
    assert assert_select_only("SELECT 1 AS a -- update اللوحة كل ساعة\n") == "SELECT 1 AS a -- update اللوحة كل ساعة\n"


# ------------------------------------------------------------------- النطاق


def test_scope_parse_and_describe():
    assert Scope.parse(True, None).describe() == "كل المراكز"
    assert Scope.parse(False, "").describe() == "بلا مركز مُسند"
    assert Scope.parse(False, "3;1, 3 ,2").branch_ids == (3, 1, 2)
    with pytest.raises(ValueError, match="غيرُ رقمي"):
        Scope.parse(False, "3,x7")
    with pytest.raises(ValueError, match="غيرُ رقمي"):
        Scope.parse(False, "main")


def test_scope_where_mirrors_dotnet():
    assert Scope.parse(True, None).where("u.ClientId") == ("1=1", [])
    assert Scope.parse(False, None).where("u.ClientId") == ("1=0", [])
    sql, params = Scope.parse(False, "1,4").where("u.ClientId")
    assert sql.startswith("EXISTS (SELECT 1 FROM Clients c WHERE c.Id = u.ClientId")
    assert "IN (%s,%s)" in sql and params == [1, 4]


# ----------------------------------------------------------------__ نقاط API


class FakeDb:
    """بديلُ قاعدةٍ في الاختبار: يَحفظ ما طُلب ويُرجع ما يُطلب منه."""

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

    def one(self, sql, params=()):
        assert_select_only(sql)
        if self.error:
            raise self.error
        return {"rows_count": 3, "first_at": dt.datetime(2026, 1, 1, 0, 0),
                "last_at": dt.datetime(2026, 1, 2, 0, 0), "v": "8.0.36"}


@pytest.fixture
def client():
    def build(rows=None, error=None, truncated=False, settings=None):
        state = State(settings or Settings.from_env(env()))
        db = FakeDb(rows, error)
        db.truncated = truncated
        state.db = db
        app.state.analytics = state
        return TestClient(app), db
    return build


def hour_rows():
    a = dt.datetime(2026, 1, 1, 10, 0)
    b = dt.datetime(2026, 1, 1, 11, 0)
    return [
        {"bucket_at": a, "client_id": 7, "online_seconds": 3600,
         "bytes_in": 100, "bytes_out": 200, "sessions": 1},
        {"bucket_at": a, "client_id": 9, "online_seconds": 1800,
         "bytes_in": 50, "bytes_out": 50, "sessions": 2},
        {"bucket_at": b, "client_id": 7, "online_seconds": 3600,
         "bytes_in": 900, "bytes_out": 100, "sessions": 1},
    ]


def test_live_needs_no_token(client):
    http, _ = client()
    r = http.get("/live")
    assert r.status_code == 200 and r.json()["ok"] is True


@pytest.mark.parametrize("path", ["/health", "/v1/usage/hourly", "/v1/usage/daily",
                                  "/v1/anomalies/usage", "/v1/anomalies/sessions",
                                  "/v1/churn/model", "/v1/churn/scores"])
def test_every_data_route_needs_token(client, path):
    http, _ = client()
    assert http.get(path).status_code == 401
    assert http.get(path, headers={"x-analytics-token": "wrong"}).status_code == 401
    assert "توكنُ الخدمةِ الداخلية غيرُ مطابق" in http.get(path, headers={"x-analytics-token": "wrong"}).json()["detail"]


def test_bearer_header_also_accepted(client):
    http, _ = client()
    assert http.get("/health", headers={"Authorization": f"Bearer {TOKEN}"}).status_code == 200


def test_health_never_prints_password(client):
    http, _ = client()
    body = http.get("/health", headers={"x-analytics-token": TOKEN}).text
    assert "s3cr3t" not in body
    data = http.get("/health", headers={"x-analytics-token": TOKEN}).json()["data"]
    assert data["readOnly"] is True and data["db"]["reachable"] is True
    assert data["db"]["UsageHourly"]["rows"] == 3


def test_hourly_groups_and_reports_scope(client):
    http, db = client(rows=hour_rows())
    r = http.get("/v1/usage/hourly?branch_ids=1,4&from=2026-01-01&to=2026-01-02",
                 headers={"x-analytics-token": TOKEN})
    assert r.status_code == 200
    data = r.json()["data"]
    assert data["scope"] == "مراكز: 1,4"
    assert [b["bytesIn"] + b["bytesOut"] for b in data["buckets"]] == [400, 1000]
    assert data["totals"]["distinctClients"] == 2
    assert data["totals"]["bytes"] == 1400
    assert data["distribution"]["peakBytes"] == 1000
    sql, params = db.statements[0]
    assert "EXISTS (SELECT 1 FROM Clients c WHERE c.Id = u.ClientId" in sql
    assert params[0] == dt.datetime(2026, 1, 1, 0, 0) and list(params[-2:]) == [1, 4]


def test_empty_scope_returns_rows_of_nothing_not_an_error(client):
    # مُقيَّدٌ بلا مركز: «1=0» في النصّ، والسقفُ أن تُرجع الخدمةُ صفراً لا 403.
    http, db = client(rows=[])
    r = http.get("/v1/usage/daily?branch_ids=", headers={"x-analytics-token": TOKEN})
    assert r.status_code == 200 and r.json()["data"]["buckets"] == []
    assert "1=0" in db.statements[0][0]


def test_client_filter_narrows_never_widens(client):
    http, db = client(rows=hour_rows())
    r = http.get("/v1/usage/hourly?branch_ids=1&client_id=7",
                 headers={"x-analytics-token": TOKEN})
    assert r.status_code == 200
    sql, params = db.statements[0]
    assert "u.ClientId = %s" in sql and params[-1] == 7
    assert "AND EXISTS" in sql


def test_bad_window_and_bad_branch_rejected_in_arabic(client):
    http, _ = client()
    h = {"x-analytics-token": TOKEN}
    r = http.get("/v1/usage/hourly?from=2026-05-05&to=2026-05-01", headers=h)
    assert r.status_code == 400 and "تسبق نهايتها" in r.json()["detail"]
    r = http.get("/v1/usage/hourly?from=2024-01-01&to=2026-01-01", headers=h)
    assert r.status_code == 400 and "أوسع من سنة" in r.json()["detail"]
    r = http.get("/v1/usage/hourly?branch_ids=main", headers=h)
    assert r.status_code == 400 and "غيرُ رقمي" in r.json()["detail"]


def test_dead_database_gives_arabic_reason_not_empty_chart(client):
    http, _ = client(error=pymysql.err.OperationalError(2003, "Can't connect (111)"))
    r = http.get("/v1/usage/hourly", headers={"x-analytics-token": TOKEN})
    assert r.status_code == 503 and "المنفذُ مرفوضٌ أو متأخر" in r.json()["detail"]
    r = http.get("/health", headers={"x-analytics-token": TOKEN})
    assert r.status_code == 503 and "غيرُ reachable" in r.json()["message"]


def test_truncation_is_announced_not_hidden(client):
    http, _ = client(rows=hour_rows(), truncated=True)
    body = http.get("/v1/usage/hourly", headers={"x-analytics-token": TOKEN}).json()
    assert body["data"]["truncated"] is True and body["meta"]["truncated"] is True


def test_sql_reaching_driver_is_select_only(client):
    # لو مرّ نصٌّ يحمل كتابةً من نقطةِ نهايةٍ ما، فالسائقُ الوهمي يرفضه قبل التنفيذ.
    http, db = client()
    with pytest.raises(ReadOnlyViolation):
        db.rows_capped("DELETE FROM UsageHourly")


def test_decimal_sums_do_not_break_the_chart(client):
    # MySQL يُرجع SUM() كـ Decimal؛ ولو بقي العمودُ object لانفرت اللوحةُ الساعيةُ وحدها.
    from decimal import Decimal
    a = dt.datetime(2026, 1, 1, 10, 0)
    rows = [{"bucket_at": a, "client_id": Decimal(7), "online_seconds": Decimal(3600),
             "bytes_in": Decimal(1000), "bytes_out": Decimal(2000), "sessions": Decimal(1)}]
    http, _ = client(rows=rows)
    r = http.get("/v1/usage/hourly", headers={"x-analytics-token": TOKEN})
    assert r.status_code == 200
    data = r.json()["data"]
    assert data["totals"]["bytes"] == 3000
    assert data["distribution"]["bytesP95"] == 3000


def test_iso_accepts_both_date_and_datetime():
    assert main_module._iso(dt.date(2026, 11, 25)) == "2026-11-25"
    assert main_module._iso(dt.datetime(2026, 11, 25, 13, 5)) == "2026-11-25 13:05:00"
    assert main_module._iso(None) is None


def test_daily_health_reports_a_date_column(client):
    # Day عمودُ date لا datetime: تمريرُ الفاصلِ إلى isoformat كان يُسقطه في فرعِ
    # الاستثناء ويعلن «الجدول غيرُ جاهز» وهو مقروءٌ تمام القراءة.
    http, _ = client()
    data = http.get("/health", headers={"x-analytics-token": TOKEN}).json()["data"]
    assert data["db"]["UsageDaily"]["rows"] == 3
    assert data["db"]["UsageDaily"]["firstAt"] == "2026-01-01 00:00:00"


def test_unexpected_error_text_does_not_leak(client, monkeypatch):
    http, _ = client()

    def boom(*_a, **_k):
        raise RuntimeError("password=s3cr3t at host db.internal:3307")

    monkeypatch.setattr(main_module, "_window", boom)
    r = TestClient(app, raise_server_exceptions=False).get(
        "/v1/usage/hourly", headers={"x-analytics-token": TOKEN})
    assert r.status_code == 500
    assert "password" not in r.text and "db.internal" not in r.text
    assert "راجع سجلَّ خدمة التحليلات" in r.text
