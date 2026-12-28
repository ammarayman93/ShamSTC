"""جردٌ للقراءةِ فقط: لكلِّ قائمةِ أدوارٍ نصّيةٍ في Controllers/ — الملفُّ والسطرُ والفعلُ
الحاملُ وسمةُ الطريقِ والسماتُ الملتصقةُ بِهِ ومجموعةُ الأدوارِ، ثمَّ سمةُ الصنفِ إن كانَ
الحارسُ على الصنفِ لا على الفعلِ. تُستعملُ لاختيارِ أبوابِ التحويلِ ومطابقةِ تكافؤِ حملةِ
الرمزِ لها، ولا تكتبُ شيئاً."""
import io
import os
import re
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")
ROOT = os.path.dirname(os.path.abspath(__file__))
CTRL = os.path.normpath(os.path.join(ROOT, "..", "Controllers"))

METHOD = re.compile(r"\[\s*Http(Get|Post|Put|Delete|Patch)\b", re.I)
ACTION = re.compile(r"public\s+(?:async\s+)?(?:Task<[^>]*>|IActionResult|string|object)\s+(\w+)\s*\(")
CLASS = re.compile(r"^\s*public\s+(?:sealed\s+)?class\s+(\w+)")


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


def attr_block(lines, at):
    """الأسطرُ المتّصلةُ_UPPER_ بسمةٍ واحدةٍ: نفسُ ما يفعلُهُ «GuardBlock» في الحارسِ."""
    i = at
    while i > 0 and lines[i - 1].strip().startswith("["):
        i -= 1
    return [lines[j].strip() for j in range(i, at)]


for path in sorted(os.listdir(CTRL)):
    if not path.endswith(".cs"):
        continue
    code = strip_comments(open(os.path.join(CTRL, path), encoding="utf-8-sig").read())
    lines = code.split("\n")
    hits = [i for i, ln in enumerate(lines) if 'Roles = "' in ln]
    if not hits:
        continue
    print(f"### {path}  ({len(hits)})")
    for i in hits:
        roles = re.search(r'Roles\s*=\s*"([^"]*)"', lines[i]).group(1)
        block = attr_block(lines, i) + [lines[i].strip()]
        name, verb = "?", ""
        for k in range(i, min(i + 16, len(lines))):
            m = ACTION.search(lines[k])
            if m:
                name = m.group(1)
                for a in range(max(0, k - 14), k + 1):
                    v = METHOD.search(lines[a])
                    if v:
                        verb = v.group(1).upper()
                break
            c = CLASS.match(lines[k])
            if c and name == "?":
                name = "(class " + c.group(1) + ")"
                break
        others = [a for a in block if "Roles" not in a]
        print(f"  {i+1:>5} {verb:<6} {name:<30} [{roles}]{'  <<' + '|'.join(others) if others else ''}")
