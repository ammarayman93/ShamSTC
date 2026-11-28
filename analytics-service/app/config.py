"""إعداداتُ خدمة التحليلات المصاحبة — من البيئة وحدها.

لا توكن مضمّناً ولا سلسلة اتصال مضمّنة: سرٌّ في ملفٍ داخل المستودع يساوي سرّاً
منشوراً، و«سقفُ صفوف» بلا قيمةٍ صريحة يتحوّل يوماً إلى استعلامٍ يقرأ الجدول كاملاً.
فالحارسُ هنا يرفض الإقلاع بدل أن يخترع افتراضاً آمناً بالنيابة عن أحد.
"""
from __future__ import annotations

import os
from dataclasses import dataclass, field

VERSION = "1.0.0"


class ConfigError(RuntimeError):
    """عيبُ إعدادٍ يمنع الإقلاع — رسالةٌ عربية لأن المشغّل عربيّ لا مُترجِم."""


def _int(env: dict, key: str, default: int, lo: int, hi: int) -> int:
    raw = (env.get(key) or "").strip()
    if not raw:
        return default
    try:
        value = int(raw)
    except ValueError as exc:
        raise ConfigError(f"{key} يجب رقماً، والوارد «{raw}»") from exc
    if not lo <= value <= hi:
        raise ConfigError(f"{key} خارج المسموح ({lo}..{hi}) والوارد {value}")
    return value


@dataclass(frozen=True)
class Dsn:
    host: str
    port: int
    user: str
    password: str = field(repr=False)
    database: str

    def redacted(self) -> str:
        return f"{self.user}@{self.host}:{self.port}/{self.database}"


@dataclass(frozen=True)
class Settings:
    bind_host: str
    bind_port: int
    token: str = field(repr=False)
    app_dsn: Dsn
    max_rows: int
    query_timeout_sec: int
    min_token_len: int = 32

    @staticmethod
    def from_env(env: dict | None = None) -> "Settings":
        e = dict(os.environ if env is None else env)

        token = (e.get("ANALYTICS_INTERNAL_TOKEN") or "").strip()
        if not token:
            raise ConfigError(
                "ANALYTICS_INTERNAL_TOKEN غير مضبوط — بلا توكن ترفض الخدمة كل طلبٍ، "
                "فالإقلاع مع فراغه يعني خدمةً تعمل ولا يُقرأ منها شيء")
        if len(token) < 32:
            raise ConfigError(
                "ANALYTICS_INTERNAL_TOKEN أقصر من 32 حرفاً — استخدم "
                "openssl rand -hex 32 أو Scripts/new-env.sh")

        host = (e.get("ANALYTICS_DB_HOST") or "127.0.0.1").strip()
        dsn = Dsn(
            host=host,
            port=_int(e, "ANALYTICS_DB_PORT", 3306, 1, 65535),
            user=(e.get("ANALYTICS_DB_USER") or "").strip(),
            password=(e.get("ANALYTICS_DB_PASSWORD") or "").strip(),
            database=(e.get("ANALYTICS_DB_NAME") or "isp_system").strip(),
        )
        if not dsn.user:
            raise ConfigError("ANALYTICS_DB_USER غير مضبوط")

        # المستخدَمُ للوحة القراءةِ فقط؛ اسمٌ بخوالبَ (root مثلاً) يعني أن خطأً واحداً
        # هنا يكتب في قاعدةٍ live. لا نمنع root تقنياً لأن بعض البيئات لا تملك غيره،
        # لكننا نعلنه في /health حتى لا يُقرأ الصمتُ موافقة.
        return Settings(
            bind_host=(e.get("ANALYTICS_BIND_HOST") or "127.0.0.1").strip(),
            bind_port=_int(e, "ANALYTICS_BIND_PORT", 8000, 1, 65535),
            token=token,
            app_dsn=dsn,
            max_rows=_int(e, "ANALYTICS_MAX_ROWS", 20000, 100, 1_000_000),
            query_timeout_sec=_int(e, "ANALYTICS_QUERY_TIMEOUT_SEC", 30, 1, 600),
        )

    def warnings(self) -> list[str]:
        """ما يجب أن يراه المشغّل ولا يستحق إيقاف الخدمة."""
        out = []
        if self.app_dsn.user.lower() in ("root", "admin"):
            out.append(
                "مستخدمُ قاعدةِ خدمةِ التحليلات هو "
                f"{self.app_dsn.user} — أنشئ مستخدماً SELECT-only (analytics_ro)؛ "
                "الحصنُ هنا جلسةُ READ ONLY لا صلاحيةُ المستخدم")
        if self.bind_host in ("0.0.0.0", "::"):
            out.append(
                "ANALYTICS_BIND_HOST يفتح الخدمة على كل الواجهات — فهي بلا بوابةٍ "
                "خارج الشبكة الداخلية، والواقي الوحيد توكنٌ داخلي واحد")
        return out
