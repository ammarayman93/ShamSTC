#!/usr/bin/env python3
# قراءةٌ فقط: يطبعُ كتلةَ الوسومِ لكلِّ بابٍ مسمّى في جدولٍ داخلي، مع رقمِ سطرِ القائمةِ النصيَّةِ.
import io
import os
import re
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

DOORS = [
    ("CashBoxesController.cs", "Create"),
    ("CashBoxesController.cs", "Update"),
    ("CashBoxesController.cs", "ManualMovement"),
    ("CashBoxesController.cs", "Transfer"),
    ("ClientIdentityController.cs", "MergeInto"),
    ("ClientIdentityController.cs", "UndoMerge"),
    ("ClientsController.cs", "Create"),
    ("ClientsController.cs", "Delete"),
    ("InvoicesController.cs", "Create"),
    ("InvoicesController.cs", "MarkAsPaid"),
    ("QuotationsController.cs", "Create"),
    ("QuotationsController.cs", "SetStatus"),
    ("QuotationsController.cs", "Convert"),
    ("QuotationsController.cs", "Delete"),
    ("PaymentsController.cs", "Pay"),
    ("SettlementsController.cs", "ApproveHandover"),
    ("SettlementsController.cs", "RejectHandover"),
    ("SettlementsController.cs", "CustodyAdvance"),
    ("SettlementsController.cs", "Undo"),
    ("SubscriptionsController.cs", "Create"),
    ("SubscriptionsController.cs", "NormalizeExpiryTime"),
    ("SubscriptionsController.cs", "Update"),
    ("AccountsController.cs", "Create"),
    ("AccountsController.cs", "Update"),
    ("BranchesController.cs", "CreateBranch"),
    ("BranchesController.cs", "UpdateBranch"),
    ("BranchesController.cs", "DeleteBranch"),
    ("BranchesController.cs", "LinkClients"),
    ("BranchesController.cs", "LinkTowers"),
    ("ClientsController.cs", "Suspend"),
    ("ClientsController.cs", "Activate"),
    ("ClientsController.cs", "GetPassword"),
    ("ClientsController.cs", "DeletePermanent"),
    ("FinancialController.cs", "AddExpense"),
    ("PaymentsController.cs", "GetAll"),
    ("StockController.cs", "ManualMovement"),
    ("SubscriberOverviewController.cs", "CLASS"),
    ("SalesController.cs", "Sell"),
    ("WarehousesController.cs", "GetAll"),
    ("TicketsController.cs", "CLASS"),
]

for fname, action in DOORS:
    path = os.path.join(ROOT, "Controllers", fname)
    lines = open(path, encoding="utf-8-sig").read().split("\n")
    if action == "CLASS":
        idx = next((i for i, l in enumerate(lines) if re.search(r"class\s+" + re.escape(fname[:-3]) + r"\b", l)), -1)
    else:
        idx = -1
        for i, l in enumerate(lines):
            if re.search(r"public\s+(?:async\s+)?(?:Task<[^()]*>|IActionResult)\s+" + re.escape(action) + r"\s*\(", l):
                idx = i
                break
    if idx < 0:
        print(f"!!! لم يُعثر على {fname}.{action}")
        continue
    start = idx
    while start - 1 >= 0 and (lines[start - 1].strip().startswith("[") or not lines[start - 1].strip()):
        if lines[start - 1].strip().startswith("["):
            start -= 1
        else:
            break
    print(f"----- {fname}:{idx + 1}  {action}")
    for j in range(start, idx + 1):
        mark = "  >>" if "Roles" in lines[j] else "    "
        print(f"{mark} {j + 1:5d} {lines[j].rstrip()}")
    print()
