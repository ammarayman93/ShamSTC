import re, io, sys
sys.stdout.reconfigure(encoding='utf-8')
src = open('PermissionSeed.cs', encoding='utf-8').read()
# strip // comments
src = re.sub(r'//[^\n]*', '', src)
m = re.search(r'DesiredRoleGrants\(\)\s*=>\s*new[^{]*\{(.*)', src, re.S)
body = m.group(1)
grants = {}
for r in re.finditer(r'\["(?P<role>[A-Za-z]+)"\]\s*=\s*new[^{]*\{(?P<codes>[^}]*)\}', body):
    codes = re.findall(r'"([a-z_][a-z0-9_]*(?:\.[a-z0-9_]+)+)"', r.group('codes'))
    grants[r.group('role')] = set(codes)
watch = ["accounts.manage","branches.manage","clients.activate","clients.delete.permanent",
         "expenses.create","payments.view","clients.password.view","tickets.manage",
         "clients.view","clients.status","clients.suspend","plans.view","plans.manage",
         "purchases.view","purchases.manage","sales.view","sales.manage",
         "stock.view","stock.movements","stock.transfer","tickets.view",
         "branches.view","warehouses.view","warehouses.manage"]
for c in watch:
    who = sorted(ro for ro, s in grants.items() if c in s)
    print(f'{c:28s} -> {",".join(who) if who else "(no template)"}')
print()
for ro, s in sorted(grants.items()):
    print(f'{ro}: {len(s)} grants')
