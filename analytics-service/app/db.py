"""الوصولُ إلى MySQL: قراءةٌ فقط، لا استثناء.

الخدمةُ تقرأ قاعدةَ التطبيق لأن صاحبَها يملكها، ولا تكتب فيها إطلاقاً: الكيانات
والأموال والصلاحيات ملكُ طبقةِ .NET وحدها. الحصنُ طبقتان — جلسةُ MySQL تُعلَن
READ ONLY فور الاتصال (فأيّ كتابةٍ تُرفض من المحرّك نفسه بالخطأ 1792)، وكلُّ نصٍّ
استعلاميٍّ يمرّ من هنا يُفحص قبل التنفيذ. لا واحدةٍ بلا الأخرى: الأولى تنجو من
خطأٍ في الثاني، والثانية تنجو من إعدادٍ نسي الإعلان.
"""
from __future__ import annotations

import re
from contextlib import contextmanager
from typing import Any, Iterable

import pymysql
import pymysql.cursors

from .config import Settings

_WRITE_WORDS = re.compile(
    r"\b(insert|update|delete|drop|alter|create|truncate|replace|grant|revoke|"
    r"rename|call|handler|load_file|into\s+outfile|into\s+dumpfile)\b",
    re.IGNORECASE,
)
_LEADING = re.compile(r"^\s*(select|with|show|explain|describe|desc)\b", re.IGNORECASE)
_SELECT_LIKE = re.compile(r"^\s*(select|with)\b", re.IGNORECASE)
_HAS_LIMIT = re.compile(r"\blimit\b", re.IGNORECASE)


class ReadOnlyViolation(RuntimeError):
    """استعلامٌ ليس قراءةً خالصة — يُرفض قبل أن يصل إلى المحرّك."""


def assert_select_only(sql: str) -> str:
    if not _LEADING.match(sql):
        raise ReadOnlyViolation("الخدمةُ قراءةٌ فقط: الاستعلام لا يبدأ بـ SELECT/WITH/SHOW")
    body = re.sub(r"'(?:[^']|'')*'", "''", sql)
    body = re.sub(r"--[^\n]*", " ", body)
    body = re.sub(r"/\*.*?\*/", " ", body, flags=re.DOTALL)
    if ";" in body.strip().strip(";"):
        raise ReadOnlyViolation("استعلامٌ واحدٌ في كل مرة — لا تُسلسَل العبارات بالفواصل")
    if _WRITE_WORDS.search(body):
        raise ReadOnlyViolation("الخدمةُ قراءةٌ فقط: نصُّ الاستعلام يحمل عبارةَ كتابةٍ أو جانبية")
    return sql


class Database:
    """اتصالٌ قصيرُ العمر لكل طلب: لا تجميدَ وصلاتٍ في عمليةٍ قد تعيش أسبوعاً."""

    def __init__(self, settings: Settings) -> None:
        self.settings = settings

    @contextmanager
    def connect(self):
        s = self.settings.app_dsn
        conn = pymysql.connect(
            host=s.host,
            port=s.port,
            user=s.user,
            password=s.password,
            database=s.database,
            charset="utf8mb4",
            cursorclass=pymysql.cursors.DictCursor,
            autocommit=True,
            connect_timeout=min(10, self.settings.query_timeout_sec),
            read_timeout=self.settings.query_timeout_sec,
            write_timeout=self.settings.query_timeout_sec,
        )
        try:
            with conn.cursor() as cur:
                cur.execute("SET SESSION TRANSACTION READ ONLY")
            conn.autocommit(False)
            yield conn
        finally:
            try:
                conn.rollback()
            finally:
                conn.close()

    def rows_capped(self, sql: str, params: Iterable[Any] = ()) -> tuple[list[dict], bool]:
        """الصفوفُ وهل كان وراءها أكثرُ من السقف: الصمتُ عند القصِّ يُنتج رسماً ناقصاً."""
        assert_select_only(sql)
        cap = int(self.settings.max_rows)
        head = sql.strip().rstrip(";")
        is_select = bool(_SELECT_LIKE.match(head))
        statement = f"{head} LIMIT {cap + 1}" if is_select and not _HAS_LIMIT.search(head) else head
        with self.connect() as conn, conn.cursor() as cur:
            cur.execute(statement, tuple(params))
            fetched = list(cur.fetchall() or [])
        truncated = len(fetched) > cap
        return (fetched[:cap] if truncated else fetched), truncated

    def rows(self, sql: str, params: Iterable[Any] = ()) -> list[dict]:
        return self.rows_capped(sql, params)[0]

    def one(self, sql: str, params: Iterable[Any] = ()) -> dict:
        rows = self.rows(sql, params)
        return rows[0] if rows else {}
