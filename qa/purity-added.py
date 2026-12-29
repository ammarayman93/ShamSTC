"""مسحُ نقاءِ السطورِ المضافةِ في الشجرةِ غيرِ الملتزَمةِ (git diff + الملفاتُ الجديدةُ).

السببُ: محرفٌ تايلانديٌّ أو CJK يختبئُ تحتَ السكونِ ولا تراهُ العينُ، واللاتينيةُ تتسللُ إلى
الشروحِ العربيةِ عندَ النسخِ واللصقِ. القياسُ على السطورِ المضافةِ وحدَها لا على الملفِ كلِّهِ،
لأنَّ القديمَ مقروءٌ ومحفوظٌ.

الاستعمالُ: python qa/purity-added.py [--cached]
«--cached» تقيسُ ما التزمَ في المنصّةِ، لأنَّ بعدَ «git add» لا يبقى في «git diff» شيءٌ.
"""
import io
import subprocess
import sys
import unicodedata

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")

ROOT = subprocess.run(["git", "rev-parse", "--show-toplevel"], capture_output=True, text=True).stdout.strip()

diff_args = ["git", "diff", "--unified=0", "--no-color"]
if "--cached" in sys.argv:
    diff_args.append("--cached")

# كلُّ سطورِ الإضافةِ: المعدّلاتُ من diff، والجديدةُ من الملفِ كلِّهِ.
added = []
diff = subprocess.run(
    diff_args,
    cwd=ROOT, capture_output=True, text=True, encoding="utf-8",
).stdout
fname = ""
for line in diff.splitlines():
    if line.startswith("+++ b/"):
        fname = line[6:]
    elif line.startswith("+") and not line.startswith("+++"):
        added.append((fname, line[1:]))

for path in subprocess.run(
    ["git", "ls-files", "--others", "--exclude-standard",
     "tests", "Controllers", "Services", "DTOs", "Models", "Helpers", "frontend/src"],
    cwd=ROOT, capture_output=True, text=True, encoding="utf-8",
).stdout.splitlines():
    if not path.endswith((".cs", ".ts", ".tsx")):
        continue
    with open(f"{ROOT}/{path}", encoding="utf-8") as fh:
        for n, line in enumerate(fh, 1):
            added.append((f"{path}:{n}", line.rstrip("\n")))

SUSPECT = [
    (0x0E00, 0x0E7F, "Thai"),
    (0x4E00, 0x9FFF, "CJK"),
    (0x3040, 0x30FF, "Kana"),
    (0xAC00, 0xD7AF, "Hangul"),
    (0x0590, 0x05FF, "Hebrew"),
    (0x0750, 0x077F, "Arabic-Supplement"),
    (0xFB50, 0xFDFF, "Arabic-Presentation-A"),
    (0xFE70, 0xFEFF, "Arabic-Presentation-B"),
    (0x200B, 0x200F, "ZeroWidth/Bidi"),
    (0x2028, 0x202F, "Line-Separator"),
]

hits = 0
for where, text in added:
    for ch in text:
        cp = ord(ch)
        for lo, hi, name in SUSPECT:
            if lo <= cp <= hi:
                hits += 1
                print(f"{where} [{name}] U+{cp:04X} {unicodedata.name(ch, '?')} | {text.strip()[:110]}")
                break

print(f"ADDED_LINES={len(added)} SUSPECT={hits}")
