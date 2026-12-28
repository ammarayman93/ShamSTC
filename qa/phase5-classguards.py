import re, sys, os, glob
sys.stdout.reconfigure(encoding='utf-8')

FILES = ["AccountsController.cs", "BranchesController.cs", "ClientsController.cs",
         "FinancialController.cs", "PaymentsController.cs", "PlansController.cs",
         "PurchasesController.cs", "SalesController.cs", "StockController.cs",
         "TicketsController.cs"]


def strip(src):
    return '\n'.join('' if (l.strip().startswith('//') or l.strip().startswith('///')) else l
                     for l in src.split('\n'))


print('#### class-level guards')
for f in FILES:
    lines = strip(open(os.path.join('Controllers', f), encoding='utf-8-sig').read()).split('\n')
    i = next((k for k, l in enumerate(lines) if re.search(r'\bclass\s+' + f[:-3] + r'\b', l)), -1)
    print('==== ' + f)
    if i < 0:
        print('   CLASS NOT FOUND')
        continue
    j = i - 1
    got = []
    while j >= 0:
        t = lines[j].strip()
        if not t:
            j -= 1
            continue
        if not t.startswith('['):
            break
        got.insert(0, (j + 1, t))
        j -= 1
    for n, t in got:
        print('   :' + str(n) + ' ' + t)
    if not got:
        print('   (NO CLASS ATTRIBUTES)')

print()
print('#### front-end GET urls by file')
pages = sorted(glob.glob('frontend/src/pages/*.tsx') + glob.glob('frontend/src/components/*.tsx'))
for p in pages:
    src = strip(open(p, encoding='utf-8').read())
    urls = sorted(set(re.findall(r"api\.get\(\s*[`'\"]([^`'\"]+)", src)))
    hit = [u for u in urls if re.match(r"/(clients|plans|purchases|sales|stock|tickets|warehouses|payments|branches|accounts)(\b|/|\?|$)", u)]
    if hit:
        print(os.path.basename(p)[:-4] + ' -> ' + ' , '.join(hit))
