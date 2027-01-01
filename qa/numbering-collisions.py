"""جردُ أرقامِ البنودِ في الوثائقِ: أينَ تكرَّرَ رقمٌ، وأينَ نجا بندٌ من العدِّ.

السببُ: السجلُّ يرقمُ بنودَهُ `(#NNN)`، والوثائقُ الأخرى تشيرُ إليها بالرقمِ نفسِهِ. العدُّ الضيّقُ
وحيدُهُ كانَ أعمى: نمطُهُ لا يرى إلا الشكلَ `(#NNN)` أو `(#NNN / 2026-12-26)`، فعنوانٌ مثلَ
`(#255 — 2.7)` أو `(§٧-أ-٣ / #322 / 2026-12-26)` أو `(#281/#282)` خارجُ العدِّ كلِّهِ — فلا يُعَدُّ
بندًا ولا يصطادُهُ حارسُ التعارضِ، وهوَ ثقبٌ صامتٌ لا تراهُ مراجعةٌ بشريةٌ.

لذا يُطبعُ مقياسانِ معًا: «strict» بالنمطِ التاريخيِّ الذي وُثِّقَتْ بهِ الجولاتُ السابقةُ، و«labels»
بمعيارِ الوسمِ (أوّلُ رقمٍ مسبوقٍ بـ`#` داخلَ قوسِ العنوانِ الأخيرِ). والفرقُ بينَهما هوَ الدليلُ
على حجمِ العمى، لا خطأٌ في أحدِهِما.

الاستعمالُ:
    python qa/numbering-collisions.py                 # لقطةٌ محليةٌ + عدَّانِ على الشاشةِ
    python qa/numbering-collisions.py --receipt FILE  # كتابةُ النصِّ نفسِهِ في FILE أيضًا
"""
import argparse
import io
import os
import re
import subprocess
import sys
import time

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")

ROOT = subprocess.run(["git", "rev-parse", "--show-toplevel"], capture_output=True, text=True).stdout.strip()
OUT = os.path.join(ROOT, "qa", "logs", "numbering-collisions.txt")

ap = argparse.ArgumentParser()
ap.add_argument("--receipt", default=None)
ARGS = ap.parse_args()


def read(*parts):
    with io.open(os.path.join(ROOT, *parts), encoding="utf-8", errors="replace") as fh:
        return fh.read()


def line_index(text):
    offsets = [0]
    for ln in text.splitlines(keepends=True):
        offsets.append(offsets[-1] + len(ln))

    def line_of(pos):
        lo, hi = 0, len(offsets) - 1
        while lo < hi:
            mid = (lo + hi) // 2
            if offsets[mid + 1] <= pos:
                lo = mid + 1
            else:
                hi = mid
        return lo + 1

    return line_of


# 1) العدُّ الضيّقُ (النمطُ التاريخيُّ): (#NNN) أو (#NNN / ذيلٌ رقميٌّ).
item = re.compile(r"^- \*\*(.+?)\s*\(#(\d{2,4})(?:\s*/\s*([0-9/\-]+))?\)\*\*[:：]?\s*$", re.M)
ch = read("CHANGELOG.md")
line_of = line_index(ch)
found = {}
for m in item.finditer(ch):
    found.setdefault(int(m.group(2)), []).append((line_of(m.start()), m.group(1)[:120]))
strict_lines = set()
for v in found.values():
    for ln, _t in v:
        strict_lines.add(ln)

# 1ب) العدُّ بالوسمِ: أيُّ عنوانٍ عريضٍ ينتهي بأقواسَ تحملُ رقمًا مسبوقًا بـ`#`؛ الوسمُ أوّلُها.
bold_head = re.compile(r"^- \*\*(.+)\*\*[:：]?\s*$")
label_tail = re.compile(r"^(.*?)\s*\(([^()]*#[^()]+)\)\s*$")
num = re.compile(r"#(\d{2,4})")
labels = {}
label_lines = set()
unlabelled = 0
for i, ln in enumerate(ch.splitlines(), 1):
    m = bold_head.match(ln)
    if not m:
        continue
    t = label_tail.match(m.group(1))
    if not t:
        unlabelled += 1
        continue
    ids = [int(x) for x in num.findall(t.group(2))]
    if not ids:
        unlabelled += 1
        continue
    label_lines.add(i)
    labels.setdefault(ids[0], []).append((i, t.group(1)[:120]))
blind = sorted(label_lines - strict_lines)

# 2) API.md: عناوينُ تحملُ أرقامَ البنودِ.
api_hits = {}
for i, ln in enumerate(read("API.md").splitlines(), 1):
    if ln.startswith("##"):
        for n in re.findall(r"#(\d{2,4})", ln):
            api_hits.setdefault(int(n), []).append((i, ln[:120]))

# 3) docs/authorization.md: عناوينُ تحملُ أرقامًا.
auth_hits = {}
for i, ln in enumerate(read("docs", "authorization.md").splitlines(), 1):
    if ln.startswith("#"):
        for n in re.findall(r"#(\d{2,4})\)", ln):
            auth_hits.setdefault(int(n), []).append((i, ln[:120]))

dup = {n: v for n, v in sorted(found.items()) if len(v) > 1}
dup2 = {n: v for n, v in sorted(labels.items()) if len(v) > 1}
extra = sorted(set(dup2) - set(dup))

strict_census = "strict_items=%d distinct=%d collisions=%d %s" % (
    sum(len(v) for v in found.values()), len(found), len(dup), sorted(dup))
label_census = "labelled_headings=%d distinct=%d collisions=%d %s" % (
    sum(len(v) for v in labels.values()), len(labels), len(dup2), sorted(dup2))
blind_census = "blind_to_strict=%d missed_collisions=%d %s unlabelled_bold=%d" % (
    len(blind), len(extra), sorted(extra), unlabelled)

buf = io.StringIO()
w = buf
w.write("== CHANGELOG.md/strict: ارقامٌ تتكرّرُ في أكثرَ من بندٍ (النمطُ التاريخيُّ للعدِّ) ==\n")
for n, v in dup.items():
    w.write("#%d\n" % n)
    for ln, t in v:
        w.write("   CHANGELOG.md:%d  %s\n" % (ln, t))
w.write(strict_census + "\n")
w.write("\n== CHANGELOG.md/labels: الوسمُ الأوّلُ في قوسِ العنوانِ الأخيرِ ==\n")
for n, v in dup2.items():
    w.write("#%d\n" % n)
    for ln, t in v:
        w.write("   CHANGELOG.md:%d  %s\n" % (ln, t))
w.write(label_census + "\n")
w.write(blind_census + "\n")
w.write("   blind_lines=%s\n" % blind)
w.write("\n== آخرُ ١٥ رقمًا (بعدِّ الوسومِ، بترتيبِ الظهورِ) ==\n")
for n, v in sorted(labels.items())[-15:]:
    w.write("#%d -> %s\n" % (n, [x[0] for x in v]))
w.write("\n== API.md: عناوينُ تحملُ أرقامَ البنودِ ==\n")
for n, v in sorted(api_hits.items()):
    for ln, t in v:
        w.write("#%d API.md:%d %s\n" % (n, ln, t))
w.write("\n== docs/authorization.md: عناينُ تحملُ أرقامًا ==\n")
for n, v in sorted(auth_hits.items()):
    for ln, t in v:
        w.write("#%d authorization.md:%d %s\n" % (n, ln, t))
w.write("\n== قراءاتُ اللحظةِ ==\n")
for p in ("CHANGELOG.md", "API.md", "DATABASE.md", os.path.join("docs", "authorization.md")):
    st = os.stat(os.path.join(ROOT, p))
    w.write("%s bytes=%d mtime=%s\n" % (p, st.st_size,
            time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(st.st_mtime))))
REPORT = buf.getvalue()

os.makedirs(os.path.dirname(OUT), exist_ok=True)
with io.open(OUT, "w", encoding="utf-8") as fh:
    fh.write(REPORT)
if ARGS.receipt:
    with io.open(os.path.join(ROOT, ARGS.receipt), "w", encoding="utf-8") as fh:
        fh.write(REPORT)

print(strict_census)
print(label_census)
print(blind_census)
print("WROTE", OUT)
