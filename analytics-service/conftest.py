"""يضيفُ جذرَ الخدمة إلى مسار الاستيراد: ``app`` حزمةٌ اسمُها عامٌّ لا اسمَ مجلّد.

بدون هذا الملف لا يعرف pytest أين يجد ``app.config`` حين تُقلَع الاختباراتُ من
مجلّد المستودع كلّه بدل أن تُقلَع من داخل ``analytics-service``.
"""
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))
