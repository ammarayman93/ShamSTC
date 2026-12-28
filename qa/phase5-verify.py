import re, os, glob, sys

sys.stdout.reconfigure(encoding="utf-8")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def strip(src):
    src = re.sub(r"/\*.*?\*/", lambda m: "\n" * m.group(0).count("\n"), src, flags=re.S)
    src = re.sub(r"//[^\n]*", "", src)
    return src


test = open(os.path.join(ROOT, "tests", "ISPSystem.Tests", "PermissionCatalogCoverageTests.cs"),
            encoding="utf-8-sig").read()
body = test[test.index("PhaseFiveDoors ="):test.index("// ====================")]
row_re = re.compile(r'^\s*\("((?:[^"\\]|\\.)*)",\s*"((?:[^"\\]|\\.)*)",\s*"((?:[^"\\]|\\.)*)"\),')
rows = []
for line in body.split("\n"):
    m = row_re.match(line)
    if m:
        rows.append(tuple(g.replace('\\"', '"') for g in m.groups()))
print("ROW_LINES=", len(re.findall(r'\(".*?",', body)), "DOOR_ROWS=", len(rows))


def guard_block(fname, anchor):
    src = strip(open(os.path.join(ROOT, "Controllers", fname), encoding="utf-8-sig").read()).split("\n")
    if anchor.startswith("method:"):
        pat = re.compile(r"public\s+(?:async\s+)?(?:Task<[^()]*>|IActionResult)\s+"
                         + re.escape(anchor[7:]) + r"\s*\(")
    else:
        pat = re.compile(r"class\s+" + re.escape(anchor[6:]) + r"\b")
    idx = next((i for i, l in enumerate(src) if pat.search(l)), -1)
    if idx < 0:
        return None
    out = []
    for i in range(idx - 1, -1, -1):
        t = src[i].strip()
        if not t:
            continue
        if not t.startswith("["):
            break
        out.insert(0, t)
    return "\n".join(out)


missing = []
for f, anchor, codes in rows:
    blk = guard_block(f, "method:" + anchor)
    want = '[HasPermission("%s")]' % codes
    if blk is None:
        missing.append((f, anchor, "NO-METHOD"))
    elif want not in blk:
        missing.append((f, anchor, "NO-ATTR"))
print("DOOR_MISMATCH=", len(missing))
for m in missing:
    print("  MISMATCH", m[0], m[1], m[2])

catalog = set(re.findall(r'\bP\(\s*"([^"]+)"', strip(open(os.path.join(ROOT, "PermissionSeed.cs"),
                                                          encoding="utf-8-sig").read())))
attr = set()
for f in glob.glob(os.path.join(ROOT, "Controllers", "*.cs")):
    for a in re.finditer(r"\[HasPermission\(([^)]*)\)", strip(open(f, encoding="utf-8-sig").read()), flags=re.S):
        attr.update(re.findall(r'"([^"]+)"', a.group(1)))
svc = {}
for f in glob.glob(os.path.join(ROOT, "Services", "*.cs")):
    if os.path.basename(f) == "PermissionService.cs":
        continue
    for m in re.finditer(r'\bconst\s+string\s+(\w+)\s*=\s*"([a-z_][a-z0-9_]*(?:\.[a-z0-9_]+)+)"',
                         strip(open(f, encoding="utf-8-sig").read())):
        svc[m.group(2)] = m.group(1)

read = attr | set(svc)
print("CATALOG=", len(catalog), "ATTR_CODES=", len(attr), "SVC_CONSTS=", len(svc))
print("ORPHANS=", sorted(catalog - read))
print("STRAYS=", sorted(read - catalog))

register = set(re.findall(r'"([a-z_][a-z0-9_.]+)"',
                          test[test.index("CatalogOnlyRegister = new"):test.index("};", test.index("CatalogOnlyRegister = new"))]))
print("REGISTER=", sorted(register))
print("REGISTER_MATCHES_MEASURED=", register == (catalog - read))
