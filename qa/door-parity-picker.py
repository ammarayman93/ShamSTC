"""آلةُ اختيارِ البابِ: لكلِّ قائمةِ أدوارٍ نصّيةٍ في Controllers/ تُحسَبُ مجموعةُ الأدوارِ،
ثمَّ تُعرَضُ رموزُ الكتالوجِ التي حملةُ منحِها — زائدَ تجاوزِ الإدارةِ — تساوي تلكَ المجموعةَ
حرفيًّا. هذهِ هي مطابقةُ التكافؤِ التي يطلبُها حارسُ سجلِّ التحويلِ، فلا يُختارَ رمزٌ
يوسّعُ بابًا ولا يُضيّقُهُ. ويُذيلُ بالجوابِ المعكوسِ: رموزٌ معلنةٌ لا يقرؤُها بابٌ.
قراءةٌ فقط، ولا تكتبُ شيئاً."""
import io
import os
import re
import sys
from collections import defaultdict

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")
ROOT = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(ROOT, ".."))

METHOD = re.compile(r"\[\s*Http(Get|Post|Put|Delete|Patch)\b", re.I)
ACTION = re.compile(r"public\s+(?:async\s+)?(?:Task<[^>]*>|IActionResult|string|object)\s+(\w+)\s*\(")
CLASS = re.compile(r"^\s*public\s+(?:sealed\s+)?class\s+(\w+)")
GATE = re.compile(r'HasPermission\(\s*((?:"[^"]+"\s*,?\s*)+)\)')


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


def read(rel):
    return strip_comments(open(os.path.join(REPO, rel), encoding="utf-8-sig").read())


def doors():
    out = []
    for path in sorted(os.listdir(os.path.join(REPO, "Controllers"))):
        if not path.endswith(".cs"):
            continue
        code = read(os.path.join("Controllers", path))
        lines = code.split("\n")
        for i, ln in enumerate(lines):
            m = re.search(r'Roles\s*=\s*"([^"]*)"', ln)
            if not m or "Authorize" not in ln:
                continue
            name, verb = "?", ""
            for k in range(i, min(i + 16, len(lines))):
                c = CLASS.match(lines[k])
                a = ACTION.search(lines[k])
                if a:
                    name = a.group(1)
                    for j in range(max(0, k - 14), k + 1):
                        v = METHOD.search(lines[j])
                        if v:
                            verb = v.group(1).upper()
                    break
                if c:
                    name = "(class " + c.group(1) + ")"
                    break
            out.append(dict(file=path, line=i + 1, name=name, verb=verb, roles=m.group(1)))
    return out


seed_raw = open(os.path.join(REPO, "PermissionSeed.cs"), encoding="utf-8-sig").read()
start = seed_raw.index("DesiredRoleGrants()")
blk = seed_raw[start:seed_raw.index("};", start)]
marks = [(m.group(1), m.start()) for m in
         re.finditer(r'\["(Employee|Support|Accountant|Technician|SalesPerson)"\]\s*=\s*new', blk)]
grants = {}
for i, (r, at) in enumerate(marks):
    end = marks[i + 1][1] if i + 1 < len(marks) else len(blk)
    grants[r] = set(re.findall(r'"([a-z][a-z.]+)"', blk[at:end]))

declared = set(re.findall(r'\bP\(\s*"([^"]+)"', strip_comments(seed_raw)))
holders = defaultdict(set)
for r, codes in grants.items():
    for c in codes:
        holders[c].add(r)

gated = set()
for folder in ("Controllers", "Services", "Hubs", "Middleware", "Helpers"):
    for dirpath, _dirs, files in os.walk(os.path.join(REPO, folder)):
        for f in files:
            if not f.endswith(".cs"):
                continue
            for gm in GATE.finditer(read(os.path.join(folder, f))):
                gated |= set(re.findall(r'"([^"]+)"', gm.group(1)))

by_set = defaultdict(list)
for c in sorted(gated):
    by_set[frozenset(holders.get(c, set()) | {"Admin"})].append(c)

print("=== لكلِّ بابٍ: الرموزُ المحرَّجةُ التي تُطابقُ قائمتَهُ مطابقةً حرفيةً ===")
for d in doors():
    s = frozenset(x.strip() for x in d["roles"].split(",") if x.strip())
    match = by_set.get(s, [])
    print(f'{d["file"]:<30} {d["line"]:>5} {d["verb"]:<6} {d["name"]:<26} '
          f'{",".join(sorted(s)):<34} {len(match):>2}  {"، ".join(match) or "— لا رمزَ مطابقًا —"}')

print()
print("=== رمزٌ معلَنٌ لا يقرؤُهُ بابٌ ===")
for c in sorted(declared - gated):
    print(f'  {c:<28} حاملوهُ: {",".join(sorted(holders.get(c, set()))) or "(لا أحد)"}')

# النظرُ معكوساً: اليتيمُ أَوَّلَ، فما من بابٍ مطابقٍ لهُ يُحوَّل إليهِ يُغلقُ الثغرتينِ
# معاً — يقرأُ الرمزَ فلا يبقى معلناً بلا بابٍ، ويُسقِطُ قائمةَ الأدوارِ بلا منحٍ جديدةٍ.
print()
print("=== لكلِّ رمزٍ لا يقرؤُهُ بابٌ: الأبوابُ المطابقةُ ===")
by_roles = defaultdict(list)
for d in doors():
    s = frozenset(x.strip() for x in d["roles"].split(",") if x.strip())
    by_roles[s].append(d)
for c in sorted(declared - gated):
    s = frozenset(holders.get(c, set()) | {"Admin"})
    ds = by_roles.get(s, [])
    print(f'  {c:<26} تسويةُ=<{",".join(sorted(s))}> أبوابٌ مطابقةٌ: {len(ds)}')
    for d in ds:
        print(f'      {d["file"]}:{d["line"]} {d["verb"]:<6} {d["name"]}')
