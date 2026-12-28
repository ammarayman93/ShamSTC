import re, sys, os, glob
sys.stdout.reconfigure(encoding='utf-8')


def strip(src):
    src = re.sub(r'/\*.*?\*/', '', src, flags=re.S)
    src = re.sub(r'//[^\n]*', '', src)
    src = re.sub(r'///[^\n]*', '', src)
    return src


catalog = set(re.findall(r'\bP\(\s*"([^"]+)"', strip(open('PermissionSeed.cs', encoding='utf-8').read())))

read = {}
for f in glob.glob(os.path.join('Controllers', '*.cs')):
    src = strip(open(f, encoding='utf-8-sig').read())
    for m in re.finditer(r'\[HasPermission\((?P<a>[^)]*)\)', src):
        for c in re.findall(r'"([^"]+)"', m.group('a')):
            read.setdefault(c, set()).add(os.path.basename(f))

for f in glob.glob(os.path.join('Services', '*.cs')):
    if os.path.basename(f) == 'PermissionService.cs':
        continue
    src = strip(open(f, encoding='utf-8-sig').read())
    for m in re.finditer(r'\bconst\s+string\s+\w+\s*=\s*"([a-z_][a-z0-9_]*(?:\.[a-z0-9_]+)+)"', src):
        read.setdefault(m.group(1), set()).add(os.path.basename(f))

print('catalog codes: ' + str(len(catalog)))
print('codes read by a guard or a service const: ' + str(len(read)))
orphans = sorted(catalog - set(read))
print('ORPHANS (' + str(len(orphans)) + '):')
for c in orphans:
    print('   ' + c)
print()
unknown = sorted(set(read) - catalog)
print('READ BUT NOT IN CATALOG (' + str(len(unknown)) + '):')
for c in unknown:
    print('   ' + c + '  <- ' + ','.join(sorted(read[c])))
