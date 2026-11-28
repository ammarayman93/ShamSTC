"""نقطةُ الإقلاع: ``python serve.py``.

الإقلاعُ يفشل بصوتٍ مسموع قبل أن يعمل نصفَ عمل: بلا توكنٍ في البيئة لا تُقلَع،
لأن خدمةً تعمل وترفض كلَّ طلبٍ أصعبُ تشخيصاً من خدمةٍ لم تعمل.
"""
from __future__ import annotations

from app.config import ConfigError, Settings
from app.main import State, app


def main() -> int:
    try:
        settings = Settings.from_env()
    except ConfigError as exc:
        print(f"إعدادٌ ناقص: {exc}")
        return 2

    app.state.analytics = State(settings)
    print(f"خدمةُ تحليلاتٍ للقراءة فقط على http://{settings.bind_host}:{settings.bind_port} "
          f"— قاعدةُ التطبيق: {settings.app_dsn.redacted()}")
    for warning in settings.warnings():
        print(f"تحذير: {warning}")

    import uvicorn

    uvicorn.run(app, host=settings.bind_host, port=settings.bind_port, log_level="info")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
