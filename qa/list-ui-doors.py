#!/usr/bin/env python
# Read-only inventory: menu path -> UI gate -> endpoints the page calls -> door codes on those routes.
# Usage: PYTHONIOENCODING=utf-8 python qa/list-ui-doors.py
import re, os, glob, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def strip(t):
    t = re.sub(r"/\*.*?\*/", "", t, flags=re.S)
    return re.sub(r"//[^\n]*", "", t)


def read(*p):
    return open(os.path.join(ROOT, *p), encoding="utf-8", errors="ignore").read()


# --- 1) backend routes -> codes ---
doors = []  # (regex_of_route, file, action, codes, literal_roles)
for f in sorted(glob.glob(os.path.join(ROOT, "Controllers", "*.cs"))):
    t = strip(open(f, encoding="utf-8").read())
    base = ""
    m = re.search(r'\[Route\("([^"]+)"\)\]', t)
    if m:
        base = m.group(1)
    cls_codes = set()
    for _a in re.findall(r'\[HasPermission\(([^)]*)\)\]', t.split("[Http")[0]):
        cls_codes |= set(re.findall(r'"([^"]+)"', _a))
    for m in re.finditer(r'((?:\[(?:Http\w+|HasPermission|Authorize)[^\n]*\]\s*\n\s*)+)public\s+[^\n;{]+\s+(\w+)\s*\(', t):
        block = m.group(1)
        verbs = re.findall(r"\[(Http\w+)(?:\(\"([^\"]*)\"\))?\]", block)
        if not verbs:
            continue
        sub = verbs[0][1] if len(verbs[0]) > 1 else ""
        full = (base + "/" + sub).replace("//", "/").rstrip("/")
        if full.startswith("api/"):
            full = full[4:]
        codes = set()
        for _a in re.findall(r'\[HasPermission\(([^)]*)\)\]', block):
            codes |= set(re.findall(r'"([^"]+)"', _a))
        roles = re.findall(r'\[Authorize\(Roles\s*=\s*"([^"]+)"\)\]', block)
        doors.append((full.lower(), os.path.basename(f), m.group(2), sorted(codes | cls_codes), roles, verbs[0][0].replace("Http", "").upper()))

# --- 2) menu gate -> page file -> endpoints ---
lay = read("frontend", "src", "components", "Layout.tsx")
app = read("frontend", "src", "App.tsx")
comp = {}
for m in re.finditer(r'<Route\s+path="([^"]*)"\s+element=\{(.*?)\}\s*/>', app, flags=re.S):
    p = "/" + m.group(1).strip("/")
    names = re.findall(r"<(\w+)", m.group(2))
    if names:
        comp.setdefault(p.rstrip("/"), names[-1])

PAGES = os.path.join(ROOT, "frontend", "src", "pages")
COMPS = os.path.join(ROOT, "frontend", "src", "components")


def page_file(name):
    for d in (PAGES, COMPS):
        p = os.path.join(d, name + ".tsx")
        if os.path.exists(p):
            return p
    return None


def endpoints(path):
    name = comp.get(path.rstrip("/"))
    fp = page_file(name) if name else None
    if not fp:
        return name, []
    t = strip(open(fp, encoding="utf-8").read())
    urls = set()
    for m in re.finditer(r"\.(?:get|post|put|patch|delete|download|upload)\(\s*[`'\"](/[^`'\"]{2,})", t):
        urls.add(m.group(1).lower().rstrip("/"))
    return name, sorted(urls)


def find_doors(url):
    tail = url.split("?")[0]
    segs = [s for s in tail.split("/") if s]
    hits = []
    for route, f, action, codes, roles, verb in doors:
        r = [s for s in route.split("/") if s]
        if not r or len(r) > len(segs):
            continue
        if any(not (rs.startswith("{") or ss.startswith("${") or rs == ss) for rs, ss in zip(r, segs)):
            continue
        hits.append((f, action, codes, roles, verb, route))
    return hits


rows = []
for m in re.finditer(r"\{\s*path:\s*'([^']+)'([^}]*)\}", lay):
    path, body = m.group(1), m.group(2)
    pm = re.search(r"permissions:\s*\[([^\]]*)\]", body)
    codes = re.findall(r"'([^']+)'", pm.group(1)) if pm else []
    rows.append((path, codes, "adminOnly: true" in body))

print("menu items: %d" % len(rows))
for path, codes, admin in rows:
    name, urls = endpoints(path)
    print("\n%s  gate=[%s]%s" % (path, ",".join(codes), "  ADMIN-ONLY" if admin else ""))
    print("  page: %s" % (name or "?"))
    for u in urls[:12]:
        h = find_doors(u)
        if not h:
            print("    %-46s -> (no door matched)" % u)
        else:
            seen = set()
            for f, a, c, r, v, rt in h[:8]:
                key = (v, tuple(c), tuple(r))
                if key in seen:
                    continue
                seen.add(key)
                print("    %-46s %s /%s/%s codes=[%s]%s" % (u, v, f.replace(".cs", ""), a, ",".join(c),
                                                           " ROLES=" + ",".join(r) if r else ""))
