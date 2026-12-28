"""ناظرُ البابِ برمزِهِ: لكلِّ قائمةِ أدوارٍ نصّيةٍ في Controllers/ يجمعُ الرموزَ التي تحملُها
سمةُ «HasPermission» على الفعلِ نفسِهِ (الحرسُ المزدوجُ القائمُ)، ثمَّ يفصلُ بينَ حالتينِ:

  (١) رمزٌ على البابِ نفسِهِ حملتُهُ + الإدارةُ = القائمةُ حرفيًّا ⇒ التحويلُ سطرٌ يُحذَفُ،
      ولا منحَ يتغيّرُ، ولا يدٌ تدخلُ ولم تكنْ داخلةً.
  (٢) لا رمزَ على البابِ، لكنَّ في الكتالوجِ رمزاً مطابقاً ⇒ يُنزَلُ الرمزُ مكانَ القائمةِ.
  (٣) لا مطابقَ البتّةَ ⇒ البابُ يبقى نصّياً، وهوَ قولٌ صادقٌ لا عيبٌ، إلّا إذا كانَ الرمزُ
      المطلوبُ لم يُخلَقْ بعدُ.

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
ROLES = re.compile(r'\[\s*Authorize\(\s*Roles\s*=\s*"([^"]*)"')
GATE = re.compile(r'HasPermission\(\s*"([^"]+)"')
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


def read(rel):
    return strip_comments(open(os.path.join(REPO, rel), encoding="utf-8-sig").read())


# ---- منحُ الكتالوجِ: دورٌ ← أكوادُهُ ----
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


def parity(code):
    return frozenset(holders.get(code, set()) | {"Admin"})


def gate_roles(s):
    return frozenset(x.strip() for x in s.split(",") if x.strip())


# ---- رموزٌ تُقرَأُ في Services/ (توسيمٌ لا بابٌ) كي لا تُحسَبَ ميتةً ----
service_reads = set()
for folder in ("Services", "Helpers", "Middleware", "Hubs"):
    for dp, _d, fns in os.walk(os.path.join(REPO, folder)):
        for f in fns:
            if not f.endswith(".cs"):
                continue
            service_reads |= set(GATE.findall(read(os.path.join(folder, f))))
            for m in re.finditer(r'"([a-z][a-z.]+(?:\.[a-z.]+)+)"', read(os.path.join(folder, f))):
                service_reads.add(m.group(1))

print("=== لكلِّ بابٍ: رموزُ بابِهِ المطابقةُ، ثمَّ رموزُ الكتالوجِ المطابقةُ ===")
kinds = defaultdict(list)
for path in sorted(os.listdir(os.path.join(REPO, "Controllers"))):
    if not path.endswith(".cs"):
        continue
    code = read(os.path.join("Controllers", path))
    lines = code.split("\n")
    for i, ln in enumerate(lines):
        m = ROLES.search(ln)
        if not m:
            continue
        want = gate_roles(m.group(1))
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
        # الرموزُ في كتلةِ الحرسِ: من سطرِ القائمةِ إلى سطرِ التوقيعِ لا أبعدَ — فما
        # بعدَهُ بابٌ آخرُ يُحسَبُ عليهِ لا عليهِ.
        end = min(i + 14, len(lines))
        for k in range(i, end):
            if ACTION.search(lines[k]) or CLASS.match(lines[k]):
                end = k + 1
                break
        block = "\n".join(lines[i:end])
        on_door = GATE.findall(block)
        on_door = [c for c in on_door if c in declared]
        exact_here = [c for c in on_door if parity(c) == want]
        elsewhere = sorted(c for c in declared
                           if c not in on_door and parity(c) == want and "Controller" not in c)
        label = ("١ حذفُ سطرٍ" if exact_here else
                 "١ رمزٌ على البابِ لا يطابقُ" if on_door else
                 "٢ رمزٌ مطابقٌ في الكتالوجِ" if elsewhere else "٣ لا مطابقَ")
        kinds[label].append((path, i + 1, verb, name, want, exact_here, on_door, elsewhere))
        print(f'{label:<30} {path}:{i + 1:<5} {verb:<6} {name:<24} <{",".join(sorted(want))}> '
              f'بابُهُ={",".join(on_door) or "—"} مطابقٌ={",".join(exact_here) or "—"} '
              f'خارجَهُ={len(elsewhere)}')

print()
print("=== الإحصاءُ ===")
for k, v in sorted(kinds.items(), key=lambda kv: -len(kv[1])):
    print(f"  {k:<30} {len(v)}")

print()
print("=== (١) أبوابٌ تحويلُها سطرٌ واحدٌ ===")
for path, line, verb, name, want, exact_here, on_door, _ in kinds["١ حذفُ سطرٍ"]:
    print(f"  {path}:{line} {verb} {name} ← {','.join(exact_here)}  <{','.join(sorted(want))}>")

print()
print("=== (١ب) رموزٌ على البابِ لكنَّ تكافأَها غيرُ قائمةٍ (توسيعٌ أو تضييقٌ) ===")
for path, line, verb, name, want, exact_here, on_door, _ in kinds["١ رمزٌ على البابِ لا يطابقُ"]:
    for c in on_door:
        p = parity(c)
        d = "أوسعُ" if p > want else "أضيقُ" if p < want else "مغايرُ"
        print(f"  {path}:{line} {name} {c}: <{','.join(sorted(p))}> {d} من <{','.join(sorted(want))}>")

print()
print("=== (٣) لا مطابقَ لها ===")
for path, line, verb, name, want, _, _, _ in kinds["٣ لا مطابقَ"]:
    print(f"  {path}:{line} {verb} {name} <{','.join(sorted(want))}>")
