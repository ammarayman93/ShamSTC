"""عدٌّ للقراءةِ فقط يحاكي «LiteralRoleLists_PerFileCount_IsTheMeasuredBaseline»: نفسُ
حذفِ التعليقاتِ ونفسُ التعبيرِ النظاميِّ، فيُخرِجُ جدولَ الملفِّ وكمَّ قوائِمِ الأدوارِ
النصيةِ ومجموعَها وأشكالَها، لمطابقةِ خطِّ الأساسِ قبلَ كتابةِ الحارسِ. لا يكتُبُ شيئاً."""
import io
import os
import re
import sys
from collections import Counter

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")
ROOT = os.path.dirname(os.path.abspath(__file__))
CTRL = os.path.normpath(os.path.join(ROOT, "..", "Controllers"))

LIST = re.compile(r'\[Authorize\(\s*Roles\s*=\s*"')


def strip_comments(text):
    out = []
    i, n = 0, len(text)
    in_str = in_char = in_ver = False
    while i < n:
        c = text[i]
        nxt = text[i + 1] if i + 1 < n else ""
        if in_ver:
            if c == "*" and nxt == "/":
                out.append("  ")
                in_ver = False
                i += 2
                continue
            out.append(c if c == "\n" else " ")
            i += 1
            continue
        if in_str or in_char:
            q = '"' if in_str else "'"
            out.append(c)
            if c == "\\":
                out.append(nxt)
                i += 2
                continue
            if c == q:
                in_str = in_char = False
            i += 1
            continue
        if c == '"':
            in_str = True
        elif c == "'":
            in_char = True
        elif c == "/" and nxt == "/":
            j = text.find("\n", i)
            j = n if j < 0 else j
            out.append(" " * (j - i))
            i = j
            continue
        elif c == "/" and nxt == "*":
            out.append("  ")
            in_ver = True
            i += 2
            continue
        out.append(c)
        i += 1
    return "".join(out)


counts = {}
shapes = Counter()
for path in sorted(os.listdir(CTRL)):
    if not path.endswith(".cs"):
        continue
    code = strip_comments(open(os.path.join(CTRL, path), encoding="utf-8-sig").read())
    n = len(LIST.findall(code))
    if n:
        counts[path] = n
    for m in re.finditer(r'\[Authorize\(\s*Roles\s*=\s*"([^"]*)"', code):
        shapes[m.group(1)] += 1

for f, n in sorted(counts.items(), key=lambda kv: (-kv[1], kv[0])):
    print(f"{n:>3}  {f}")
print("TOTAL=", sum(counts.values()), "FILES=", len(counts))
print("SHAPES=", len(shapes))
for s, n in sorted(shapes.items()):
    print(f"  {n:>3}  \"{s}\"")
