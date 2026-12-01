"""براهينُ مولّدِ البياناتِ المحاكاة (#123): الحارسُ قبلَ المولّد.

ما يُمتَحَنُ هنا حدودٌ لا أرقام: اسمُ قاعدةٍ حيٍّ يُرفضُ ولو أُرفِقَ بالتأكيد، اتصالٌ
يُحالُ إلى غيرِ ما طُلبَ يُرفضُ قبلَ أولِ INSERT، ولا شيءَ في الأداةِ يملكُ مساراً
لكتابةِ جدولٍ غيرِ radacct. التوليدُ نفسُه يُمتَحَنُ بالشكلِ لا بالقيمة: عددُ الأعمدةِ
في كلِّ صفٍّ يساوي عددَ علاماتِ الاستفهامِ في الاستعلامِ، وإلا صارَ نصفُ الصفوفِ
كتبتها في نصفِ العمودِ الخطأ بصمتٍ لا يُرى إلا بعدَ شهرٍ من الرسومِ البيانيةِ الكاذبة.
"""
from __future__ import annotations

import datetime as dt
import random
import re

import pytest

import synthetic as syn

# --------------------------------------------------------------- الحارسُ


def test_throwaway_name_is_accepted():
    syn.guard_database("isp_synth123", "isp_synth123", allow_any=False, confirmed="")


@pytest.mark.parametrize("name", ["isp_system", "radius", "ISP_PROD", "production", "shamstc"])
def test_live_names_refused_even_with_confirmation(name):
    with pytest.raises(syn.GuardError, match="قاعدةِ نشر"):
        syn.guard_database(name, name, allow_any=True, confirmed=name)


def test_environment_db_name_is_protected():
    with pytest.raises(syn.GuardError, match="قاعدةِ نشر"):
        syn.guard_database("my_live", "my_live", allow_any=True, confirmed="my_live",
                           extra_protected={"my_live"})


def test_redirect_connection_is_refused():
    """طلبتَ رَميًّا وفتحَتِ السلسلةُ حيًّا: الرفضُ أولُ شيءٍ يفعلُه الاتصال."""
    with pytest.raises(syn.GuardError, match="السيرفرُ يقول"):
        syn.guard_database("isp_synth123", "isp_system", allow_any=False, confirmed="")


def test_unfamiliar_name_needs_two_keys():
    with pytest.raises(syn.GuardError, match="لا يشبه قاعدةً رَميًّا"):
        syn.guard_database("warehouse", "warehouse", allow_any=False, confirmed="")
    with pytest.raises(syn.GuardError, match="بلا تأكيدٍ مطابق"):
        syn.guard_database("warehouse", "warehouse", allow_any=True, confirmed="warehous")
    syn.guard_database("warehouse", "warehouse", allow_any=True, confirmed="warehouse")


@pytest.mark.parametrize("name", ["", "isp-synth", "drop table", "1isp", "a" * 70, "isp_; DELETE"])
def test_non_identifier_refused(name):
    with pytest.raises(syn.GuardError, match="معرّفاً صالحاً"):
        syn.guard_database(name, name or "x", allow_any=True, confirmed=name or "x")


def test_env_reader_takes_only_db_name_and_drops_comments(tmp_path):
    f = tmp_path / ".env"
    f.write_text('DB_NAME="isp_live"\n# DB_NAME=commented\nJWT_KEY=never-read-here\n'
                 'DB_NAME=isp_other   # trailing note\n', encoding="utf-8")
    assert syn.env_database_names(f) == {"isp_live", "isp_other"}


def test_env_reader_survives_missing_file(tmp_path):
    assert syn.env_database_names(tmp_path / "nope.env") == set()


class _FakeCursor:
    def __init__(self, rows):
        self._rows = rows                     # مرجعٌ واحدٌ لكل تكراراتِ الاتصالِ: ما يُقرأ يُستهلك

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False

    def execute(self, sql, params=None):
        self.sql = sql

    def fetchone(self):
        return self._rows.pop(0) if self._rows else None


class _FakeConn:
    def __init__(self, rows):
        self._rows = list(rows)
        self.closed = False

    def cursor(self):
        return _FakeCursor(self._rows)

    def close(self):
        self.closed = True


def _args(**over):
    import argparse

    base = dict(database="isp_synth123", host="127.0.0.1", port="3307", user="root",
                allow_any_database=False, confirm=None)
    base.update(over)
    return argparse.Namespace(**base)


def test_missing_radacct_refused_before_any_write(monkeypatch):
    """قاعدةٌ رَميٌّ باسمٍ صحيحٍ لكن بلا مخطط: رسالةٌ عربيةٌ لا انهيارُ pymysql."""
    conn = _FakeConn([{"db": "isp_synth123"}, None])
    monkeypatch.setattr(syn.pymysql, "connect", lambda **kw: conn)
    with pytest.raises(syn.GuardError, match="لا جدولَ radacct"):
        syn.connect(_args())
    assert conn.closed


def test_connect_writes_nothing_before_the_schema_probe(monkeypatch):
    conn = _FakeConn([{"db": "isp_synth123"}, {"c": 1}])
    seen = []
    monkeypatch.setattr(syn.pymysql, "connect", lambda **kw: conn)
    monkeypatch.setattr(_FakeCursor, "execute",
                        lambda self, sql, params=None: seen.append(sql))
    assert syn.connect(_args()) is conn
    assert not [s for s in seen if re.match(r"\s*(INSERT|UPDATE|DELETE|CREATE|DROP)", s, re.I)]


@pytest.mark.parametrize("bad", ["", "a" * 25, "stamp; DROP", "with space", "naïve"])
def test_stamp_guard(bad):
    with pytest.raises(syn.GuardError):
        syn.check_stamp(bad)


def test_stamp_guard_accepts_normal_usage():
    assert syn.check_stamp("2612011530") == "2612011530"
    assert syn.check_stamp("probe_A_1") == "probe_A_1"


# ------------------------------------------------------------ شكلُ الصفّ


def test_insert_column_count_matches_placeholders():
    cols = re.search(r"INSERT INTO radacct\s*\((.*?)\)\s*VALUES", syn.INSERT_SQL, re.S).group(1)
    assert len([c.strip() for c in cols.split(",")]) == syn.INSERT_SQL.count("%s")


def test_row_shape_matches_the_statement():
    p = syn.make_profiles(3, random.Random(1), ["10.50.0.9"])[0]
    row = syn.session_row("st1", 7, p, dt.datetime(2026, 11, 1, 20, 0), 30.0, random.Random(2))
    assert len(row) == syn.INSERT_SQL.count("%s")
    assert len(row) == len([c.strip() for c in re.search(
        r"INSERT INTO radacct\s*\((.*?)\)\s*VALUES", syn.INSERT_SQL, re.S).group(1).split(",")])
    assert row[0].startswith("SYNTH-st1-")
    assert len(row[1]) == 32                      # acctuniqueid VARCHAR(32) NOT NULL UNIQUE
    assert isinstance(row[syn.COL_BYTES_IN], int) and row[syn.COL_BYTES_IN] > 0
    assert isinstance(row[syn.COL_BYTES_OUT], int)
    assert row[syn.COL_USERNAME] == p.username
    assert row[19] != ""                          # سببُ إنهاءٍ لجلسةٍ مقفلة


def test_open_row_is_marked_the_way_radius_leaves_it():
    p = syn.make_profiles(2, random.Random(1), ["10.50.0.9"])[0]
    row = syn.session_row("st1", 8, p, dt.datetime.now() - dt.timedelta(minutes=30),
                          60.0, random.Random(3), open_row=True)
    assert row[9] is None                         # acctstoptime
    assert row[19] == ""                          # بلا سببِ إنهاءٍ بعدُ
    assert row[10] == 300                         # فاصلُ التحديثاتِ interim أبطأ
    assert len(row) == syn.INSERT_SQL.count("%s")


def test_stamped_ids_do_not_collide_across_runs():
    p = syn.make_profiles(4, random.Random(5), ["10.50.0.9"])[0]
    ids = {syn.session_row("a", 1, p, dt.datetime(2026, 1, 1), 10.0, random.Random(1))[1],
           syn.session_row("b", 1, p, dt.datetime(2026, 1, 1), 10.0, random.Random(1))[1]}
    assert len(ids) == 2                           # acctuniqueid فريدٌ في المخطط


def test_tags_live_inside_the_session_id_not_invented_columns():
    p = syn.make_profiles(2, random.Random(1), ["10.50.0.9"])[0]
    row = syn.session_row("st1", 9, p, dt.datetime(2026, 11, 1, 21, 0), 5.0,
                          random.Random(4), tag="spike-")
    assert row[0] == "SYNTH-st1-spike-0000009"
    assert len(row[0]) <= 64


# ----------------------------------------------------- واقعيةُ التوزيعات


def test_generation_is_deterministic_per_seed():
    a = syn.make_profiles(9, random.Random(42), ["10.50.0.1", "10.50.0.2"])
    b = syn.make_profiles(9, random.Random(42), ["10.50.0.1", "10.50.0.2"])
    assert [(p.username, p.peak_hour, p.mbps, p.nas_ip) for p in a] == \
           [(p.username, p.peak_hour, p.mbps, p.nas_ip) for p in b]


def test_profile_usernames_are_realm_form_and_stable():
    a = syn.make_profiles(5, random.Random(3), ["10.50.0.1"])
    assert all(p.username.endswith("@sham.net") for p in a)
    assert all(re.match(r"^synth\d{4}@sham\.net$", p.username) for p in a)
    assert all(re.match(r"^AA(:[0-9A-F]{2}){5}$", p.mac) for p in a)


def test_hour_weight_peaks_near_the_profile_peak():
    p = syn.Profile("u", 20.5, 2.4, 0.08, 3.0, 60.0, 4.0, 0.05, 0.9, "10.50.0.1",
                    "10.64.1.1", "AA:00:00:00:00:00")
    weights = {h: syn.hour_weight(h, p, weekend=False) for h in range(24)}
    assert max(weights, key=weights.get) in (20, 21)
    assert weights[4] < weights[20]
    assert all(w >= 0 for w in weights.values())


def test_weekend_is_busier_than_weekday_at_the_same_hour():
    p = syn.Profile("u", 20.5, 2.4, 0.08, 3.0, 60.0, 4.0, 0.05, 0.9, "10.50.0.1",
                    "10.64.1.1", "AA:00:00:00:00:00")
    assert syn.hour_weight(15, p, weekend=True) > syn.hour_weight(15, p, weekend=False)


def test_draw_start_stays_inside_the_requested_day():
    p = syn.make_profiles(6, random.Random(11), ["10.50.0.1"])[0]
    day = dt.date(2026, 10, 7)
    for _ in range(300):
        s = syn.draw_start(random.Random(1), day, p)
        assert s.date() == day


def test_cause_vocabulary_is_what_noc_reads():
    rng = random.Random(7)
    seen = {syn.pick_cause(rng) for _ in range(4000)}
    assert {"User-Request", "Idle-Timeout"} <= seen
    assert seen <= {name for name, _ in syn.CAUSES}


def test_bytes_track_session_length_not_only_speed():
    p = syn.make_profiles(1, random.Random(2), ["10.50.0.1"])[0]
    short = syn.session_row("s", 1, p, dt.datetime(2026, 1, 1, 20), 5.0, random.Random(9))
    long_ = syn.session_row("s", 2, p, dt.datetime(2026, 1, 1, 20), 300.0, random.Random(9))
    assert long_[syn.COL_BYTES_IN] > 20 * short[syn.COL_BYTES_IN]


def test_only_radacct_is_ever_named_as_a_write_target():
    """لا مسارَ في الملفِ يكتبُ في جدولٍ غيرِ radacct: البحثُ عن INSERT يثبّتُه."""
    src = open(syn.__file__, encoding="utf-8").read()
    writes = re.findall(r"\b(INSERT\s+INTO|UPDATE|DELETE\s+FROM|REPLACE\s+INTO)\s+`?([A-Za-z_]+)`?",
                        src, re.I)
    tables = {t.lower() for _, t in writes}
    assert tables <= {"radacct", "information_schema"}, tables
