import re, sys, os
sys.stdout.reconfigure(encoding='utf-8')

DOORS = [
    ("AccountsController.cs", "Create"), ("AccountsController.cs", "Update"),
    ("BranchesController.cs", "CreateBranch"), ("BranchesController.cs", "UpdateBranch"),
    ("BranchesController.cs", "DeleteBranch"), ("BranchesController.cs", "LinkClients"),
    ("BranchesController.cs", "LinkTowers"),
    ("ClientsController.cs", "GetAll"), ("ClientsController.cs", "GetLiveStats"),
    ("ClientsController.cs", "Activate"), ("ClientsController.cs", "Suspend"),
    ("ClientsController.cs", "DeletePermanent"),
    ("FinancialController.cs", "AddExpense"),
    ("PaymentsController.cs", "GetAll"),
    ("PlansController.cs", "Get"), ("PlansController.cs", "GetById"),
    ("PurchasesController.cs", "GetAll"),
    ("SalesController.cs", "GetAll"),
    ("StockController.cs", "GetStock"), ("StockController.cs", "GetLowStock"),
    ("StockController.cs", "GetMovements"),
    ("TicketsController.cs", "GetAll"), ("TicketsController.cs", "UpdateStatus"),
]


def strip_comments(src):
    out = []
    for line in src.split('\n'):
        t = line.strip()
        if t.startswith('//') or t.startswith('///'):
            out.append('')
            continue
        out.append(re.sub(r'//[^"\n]*$', '', line))
    return '\n'.join(out)


def block(fname, action):
    lines = strip_comments(open(os.path.join('Controllers', fname), encoding='utf-8-sig').read()).split('\n')
    pat = re.compile(r'public\s+(?:async\s+)?(?:Task<[^()]*>|IActionResult)\s+' + re.escape(action) + r'\s*\(')
    idx = next((i for i, l in enumerate(lines) if pat.search(l)), -1)
    if idx < 0:
        return None, 'ACTION NOT FOUND'
    i = idx - 1
    got = []
    while i >= 0:
        t = lines[i].strip()
        if not t:
            i -= 1
            continue
        if not t.startswith('['):
            break
        got.insert(0, (i + 1, t))
        i -= 1
    return (idx + 1, lines[idx].strip()), got


for fname, action in DOORS:
    decl, attrs = block(fname, action)
    print('==== ' + fname + '.' + action)
    if decl is None:
        print('   ' + attrs)
        continue
    for n, t in attrs:
        print('   :' + str(n) + ' ' + t)
    print('   decl :' + str(decl[0]) + ' ' + decl[1][:100])
    if not attrs:
        print('   (NO ATTRIBUTES)')
