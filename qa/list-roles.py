import re, os, sys

root = sys.argv[1] if len(sys.argv) > 1 else "Controllers"
BS = chr(92)


def strip(src):
    out = []
    i = 0
    q = None
    n = len(src)
    while i < n:
        c = src[i]
        nxt = src[i + 1] if i + 1 < n else ""
        if q:
            out.append(c)
            if c == BS and nxt:
                out.append(nxt)
                i += 2
                continue
            if c == q:
                q = None
            i += 1
            continue
        if c == '"' or c == "'":
            q = c
            out.append(c)
            i += 1
            continue
        if c == "/" and nxt == "/":
            while i < n and src[i] != "\n":
                i += 1
        elif c == "/" and nxt == "*":
            i += 2
            while i + 1 < n and not (src[i] == "*" and src[i + 1] == "/"):
                if src[i] == "\n":
                    out.append("\n")
                i += 1
            i += 2
        else:
            out.append(c)
            i += 1
    return "".join(out)


pat = re.compile(r'\[Authorize\(\s*Roles\s*=\s*"([^"]*)"')
rows = []
for dirpath, _, files in os.walk(root):
    for f in sorted(files):
        if not f.endswith(".cs"):
            continue
        p = os.path.join(dirpath, f)
        lines = strip(open(p, encoding="utf-8-sig").read()).split("\n")
        for idx, l in enumerate(lines):
            m = pat.search(l)
            if not m:
                continue
            decl = ""
            for j in range(idx + 1, min(idx + 10, len(lines))):
                s = lines[j].strip()
                if not s or s.startswith("["):
                    continue
                decl = s
                break
            rows.append((os.path.relpath(p, root).replace(os.sep, "/"), idx + 1, m.group(1), decl[:120]))

print("TOTAL=%d FILES=%d" % (len(rows), len(set(r[0] for r in rows))))
for r in rows:
    print("%s:%d | \"%s\" | %s" % r)
