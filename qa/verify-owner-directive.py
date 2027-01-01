"""التحقُّقُ من بصمةِ أمرِ المالكِ المحفوظِ في المستودعِ.

السببُ: كلُّ صلاحيةِ commit/push/merge/deploy في جولةِ 2027-01-01 مشتقٌّ من النصِّ المحفوظِ في
`engineering-delivery/OWNER-DIRECTIVE-20270101.md`. إنْ لم تكنِ البصمةُ المدوَّنةُ في رأسِ الملفِّ
قابلةً لإعادةِ الإنتاجِ بأمرٍ واحدٍ، بقيتِ البصمةُ ادعاءً لا دليلًا — ومنهُا ما ضاعَ في النقلِ.

الاستعمالُ: python qa/verify-owner-directive.py
يخرجُ بصفرٍ عندَ التطابقِ، وبواحدٍ عندَ أيِّ انحرافٍ في العددِ أو البصمةِ.
"""
import hashlib
import io
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")

PATH = "engineering-delivery/OWNER-DIRECTIVE-20270101.md"
HEADER_LINES = 13
EXPECTED_SHA = "0b9acad5e7cf1c00858edffa665decb8052e1ca0bd80c89da2e70fb8213cf390"
EXPECTED_LINES = 124
EXPECTED_CHARS = 3952

with io.open(PATH, encoding="utf-8") as fh:
    text = fh.read()

body = "\n".join(text.split("\n")[HEADER_LINES:]).strip()
digest = hashlib.sha256(body.encode("utf-8")).hexdigest()
nlines = len(body.split("\n"))
nchars = len(body)

print(f"FILE            = {PATH}")
print(f"BODY_LINES      = {nlines}  (expected {EXPECTED_LINES})")
print(f"BODY_CHARS      = {nchars}  (expected {EXPECTED_CHARS})")
print(f"BODY_SHA256     = {digest}")
print(f"RECORDED_SHA256 = {EXPECTED_SHA}")

ok = digest == EXPECTED_SHA and nlines == EXPECTED_LINES and nchars == EXPECTED_CHARS
print("RESULT          = " + ("PASS" if ok else "FAIL"))
sys.exit(0 if ok else 1)
