"""زبونٌ صغيرٌ لبابِ /notify يركبُ مع الجسرِ في الحاويةِ نفسِها (#252).

لماذا ملفٌّ مستقلٌّ لا سطرُ أوامرَ طويلٌ في سكربتِ المضيفِ؟ سببانِ لا ثالثَ لهما:

1. المفتاحُ يُقرَأُ من بيئةِ الحاويةِ، فلا يمرُّ في argv ولا يظهرُ في ps ولا في سجلِّ
   cron — والمفتاحُ نفسُهُ يفتحُ بابَ رسائلِ المشتركين، فسطرٌ مرئيٌّ في قائمةِ العملياتِ
   يساوي مفتاحاً تحتَ البابِ.
2. النصُّ قد يحملُ مساراتٍ واقتباساتٍ لا تُؤمَنُ في سطرِ أوامرَ، فيُقرَأُ من stdin كما هو.

الطريقُ هو السببُ الثالثُ الضمنيُّ: من داخلِ الحاويةِ يكونُ مصدرُ الصلةِ 127.0.0.1 حقّاً،
فالبابُ لا يحتاجُ منفذاً منشوراً ولا استثناءً في قائمةِ الشبكاتِ — الجسرُ لا يفتحُ باباً
جديداً ليُعلَمَ بعطلٍ، بل يُسمَعُ من حلقةِ الوصولِ حيثُ يقفُ أصلاً.

الخروجُ بالأرقامِ لا بالمشاعرِ حتى يفرِّقَ صاحبُهُ في cron:
0 = قُبلَ الإنذارُ (في الطابورِ أو أُجِّلَ عمداً)، 1 = رُفِضَ أو تعذّرَ، 2 = لا نصَّ.
"""
import json
import os
import sys
import urllib.error
import urllib.request

EXIT_OK = 0
EXIT_FAILED = 1
EXIT_EMPTY = 2


def build_request(text, severity, port, token):
    payload = json.dumps({"severity": severity, "text": text}, ensure_ascii=False).encode("utf-8")
    return urllib.request.Request(
        f"http://127.0.0.1:{port}/notify",
        data=payload,
        method="POST",
        headers={"Content-Type": "application/json", "Authorization": "Bearer " + token},
    )


def main(argv):
    severity = (argv[1].strip().lower() if len(argv) > 1 and argv[1].strip() else "warning")
    try:
        text = sys.stdin.read().strip()
    except Exception as ex:
        print(f"تعذّرتْ قراءةُ النصِّ من stdin: {ex}", file=sys.stderr)
        return EXIT_EMPTY
    if not text:
        print("لا نصَّ في stdin — لا إنذارَ يُرسَلُ.", file=sys.stderr)
        return EXIT_EMPTY

    token = os.environ.get("BRIDGE_TOKEN", "")
    if not token:
        # لا نصَّ هنا يصفُ المفتاحَ ولا طوله: السجلُّ يقرؤهُ من يسجّ الدخول.
        print("BRIDGE_TOKEN غيرُ مضبوطٍ في بيئةِ الحاويةِ — الإنذارُ موصدٌ.", file=sys.stderr)
        return EXIT_FAILED

    request = build_request(text, severity, os.environ.get("PORT", "8099"), token)
    try:
        with urllib.request.urlopen(request, timeout=15) as response:
            body = response.read().decode("utf-8", "replace")
            code = response.status
    except urllib.error.HTTPError as ex:
        body = ex.read().decode("utf-8", "replace")
        code = ex.code
    except Exception as ex:
        print(f"لم يصل الإنذارُ إلى الجسرِ: {ex}", file=sys.stderr)
        return EXIT_FAILED

    try:
        answer = json.loads(body)
    except ValueError:
        answer = {}

    status = str(answer.get("status") or "")
    if status in ("queued", "suppressed"):
        # الترحيلُ قرارُ الجسرِ لا عطلٌ في السلسلةِ: الفحصُ القادمُ يأتي بنفسِهِ.
        print("بُلِّغَ الإنذارُ للجسرِ" if status == "queued" else "أُجِّلَ الإنذارُ (سقفٌ أو تكرارٌ)")
        return EXIT_OK
    print(f"رُفضَ الإنذارُ (HTTP {code}): {answer.get('error') or body[:200]}", file=sys.stderr)
    return EXIT_FAILED


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
