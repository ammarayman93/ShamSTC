using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    public class LedgerImportException : Exception
    {
        public LedgerImportException(string message) : base(message) { }
    }

    public class LedgerImportIssue
    {
        public int Row { get; set; }
        public string Ref { get; set; }
        /// <summary>Error يمنع التطبيق، Warning يُعرض ولا يمنع.</summary>
        public string Severity { get; set; }
        public string Code { get; set; }
        public string Message { get; set; }
    }

    public class LedgerImportEntryPreview
    {
        public string Ref { get; set; }
        public string ImportRef { get; set; }
        public DateTime Date { get; set; }
        public string Description { get; set; }
        public int Lines { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
        public bool AlreadyImported { get; set; }
    }

    public class LedgerImportPlan
    {
        public string Batch { get; set; }
        public string Prefix { get; set; }
        public int RowCount { get; set; }
        public int EntryCount { get; set; }
        public int LineCount { get; set; }
        public int WillCreate { get; set; }
        public int WillSkip { get; set; }
        public decimal TotalDebit { get; set; }
        public decimal TotalCredit { get; set; }
        public bool CanApply { get; set; }
        public List<string> NewAccounts { get; } = new();
        public List<string> Remapped { get; } = new();
        public List<LedgerImportIssue> Issues { get; } = new();
        public List<LedgerImportEntryPreview> Preview { get; } = new();
        public int ErrorCount => Issues.Count(i => i.Severity == "Error");
        public int WarningCount => Issues.Count(i => i.Severity == "Warning");
    }

    public class LedgerImportResult
    {
        public string Batch { get; set; }
        public int CreatedEntries { get; set; }
        public int CreatedLines { get; set; }
        public int SkippedExisting { get; set; }
        public int CreatedAccounts { get; set; }
        public int DeletedEntries { get; set; }
        public decimal TotalDebit { get; set; }
        public List<string> SampleRefs { get; } = new();
    }

    /// <summary>
    /// جسر استيراد الدفاتر: يقرأ مستنداً مسطّحاً (ref/date/description/account/debit/credit)
    /// ويحوّله إلى قيود مزدوجة القيد على دليل الحسابات الحالي.
    ///
    /// التصميم مقصود على ثلاث حالات بلا حالة وسيطة مخزّنة:
    ///  - Analyze: كل الفحوص قبل أي كتابة، ليرى المحاسب الأخطاء بملف واحد بدل ٤٠٠ رسالة.
    ///  - Apply: معاملة واحدة، وكل مرجع يُحوَّل إلى IMP-{batch}-{ref} فيتكرّر الاستيراد بأمان.
    ///  - Undo: يحذف قيود الدفعة باسمها فقط — وهو الاستثناء الوحيد على «القيود لا تُحذف»،
    ///    لأن استيراداً غلطاً يجب أن يزول أثره كاملاً لا أن يُقابل بقيد عكسي يُبقي الضجيج.
    /// </summary>
    public class LedgerImportService
    {
        private const int MaxReferenceLength = 40;
        private static readonly Regex BatchPattern = new Regex(@"^[A-Za-z0-9][A-Za-z0-9.\-]{0,15}$", RegexOptions.Compiled);

        private readonly AppDbContext _context;
        private readonly AccountingService _accounting;
        private readonly AuditService _audit;

        public LedgerImportService(AppDbContext context, AccountingService accounting, AuditService audit)
        {
            _context = context;
            _accounting = accounting;
            _audit = audit;
        }

        private class Draft
        {
            public string Ref;
            public string ImportRef;
            public DateTime? Date;
            public string Description;
            public int FirstRow;
            public decimal Debit;
            public decimal Credit;
            public bool AlreadyImported;
            public List<LedgerImportRow> Rows = new List<LedgerImportRow>();
        }

        public static string PrefixFor(string batch) => $"IMP-{batch}-";

        public async Task<LedgerImportPlan> AnalyzeAsync(LedgerImportDocument doc, string batch, bool createMissingAccounts)
        {
            batch = (batch ?? "").Trim();
            var plan = new LedgerImportPlan { Batch = batch, Prefix = PrefixFor(batch) };

            if (string.IsNullOrEmpty(batch) || !BatchPattern.IsMatch(batch))
            {
                plan.Issues.Add(new LedgerImportIssue
                {
                    Severity = "Error",
                    Code = "bad_batch",
                    Message = "اسم الدفعة لازم يكون لاتينياً بلا مسافات (مثال shamtechpos-2024) وأقصر من 17 محرفاً: " +
                              "الدفعات هي ما يُميَّز بها الاستيراد عند التراجع."
                });
                return plan;
            }

            foreach (var formatError in doc.FormatErrors)
                plan.Issues.Add(new LedgerImportIssue { Severity = "Error", Code = "format", Row = 0, Message = formatError });
            if (doc.FormatErrors.Count > 0) return plan;

            var accounts = await _context.Accounts
                .Select(a => new { a.Code, a.Name, a.IsActive, a.IsPostable })
                .ToListAsync();
            var byCode = accounts
                .GroupBy(a => (a.Code ?? "").Trim())
                .ToDictionary(g => g.Key, g => g.ToList());

            var drafts = Group(plan.Batch, doc, out var orphanIssues);
            foreach (var orphan in orphanIssues) Issue(plan, orphan.Row, null, "no_ref", orphan.Message);
            plan.RowCount = doc.Rows.Count;

            foreach (var d in drafts)
            {
                if (d.ImportRef.Length > MaxReferenceLength)
                {
                    Issue(plan, d.FirstRow, d.Ref, "too_long",
                        $"المرجع بعد إضافة بادئة الدفعة يصير {d.ImportRef.Length} محرفاً والحد {MaxReferenceLength}: " +
                        "اختصر اسم الدفعة أو ادمج القيود.");
                    continue;
                }

                if (d.Rows.Count < 2)
                {
                    Issue(plan, d.FirstRow, d.Ref, "single_line",
                        "قيد بسطر واحد — القيد المزدوج يحتاج سطرين على الأقل (مدين مقابل دائن).");
                }

                var dated = d.Rows.FirstOrDefault(r => r.Date.HasValue);
                if (dated == null)
                {
                    Issue(plan, d.FirstRow, d.Ref, "bad_date",
                        "لا تاريخ صالح في القيد: " + (d.Rows.First().DateError ?? "حقل التاريخ فارغ"));
                }
                else
                {
                    d.Date = dated.Date;
                    foreach (var r in d.Rows.Where(r => r.DateError != null && r.Date == null))
                        Issue(plan, r.RowNumber, d.Ref, "bad_date", r.DateError);
                }

                foreach (var r in d.Rows)
                {
                    if (string.IsNullOrWhiteSpace(r.AccountCode))
                    {
                        Issue(plan, r.RowNumber, d.Ref, "no_account", "لا كود حساب في هذا السطر.");
                        continue;
                    }
                    if (r.AmountError != null)
                    {
                        Issue(plan, r.RowNumber, d.Ref, "bad_amount", r.AmountError);
                        continue;
                    }

                    var debit = Math.Round(r.Debit, 2);
                    var credit = Math.Round(r.Credit, 2);

                    if (debit < 0 || credit < 0)
                    {
                        Issue(plan, r.RowNumber, d.Ref, "negative_amount",
                            $"مبلغ سالب ({(debit < 0 ? debit : credit):N2}) — انقله إلى الجهة المقابلة بدل الإشارة.");
                        continue;
                    }
                    if (debit > 0 && credit > 0)
                    {
                        Issue(plan, r.RowNumber, d.Ref, "both_sides",
                            $"السطر مدين ({debit:N2}) ودائن ({credit:N2}) معاً — جهة واحدة لكل سطر.");
                        continue;
                    }
                    if (debit == 0 && credit == 0)
                    {
                        Issue(plan, r.RowNumber, d.Ref, "zero_amount", "سطر بصفر على الطرفين.");
                        continue;
                    }

                    d.Debit += debit;
                    d.Credit += credit;

                    var code = doc.Resolve(r.AccountCode);
                    if (code != r.AccountCode && !plan.Remapped.Contains($"{r.AccountCode} → {code}"))
                        plan.Remapped.Add($"{r.AccountCode} → {code}");

                    if (!byCode.TryGetValue(code, out var matches))
                    {
                        if (createMissingAccounts)
                        {
                            if (!plan.NewAccounts.Contains(code)) plan.NewAccounts.Add(code);
                        }
                        else
                        {
                            Issue(plan, r.RowNumber, d.Ref, "unknown_account",
                                $"الحساب {code} غير موجود في دليل الحسابات — أنشئه أو فعّل إنشاء الحسابات الناقصة.");
                        }
                        continue;
                    }

                    if (matches.Count > 1)
                        Issue(plan, r.RowNumber, d.Ref, "duplicate_account_code",
                            $"كود الحساب {code} مكرر في دليل الحسابات ({matches.Count} مرة) — اوحّد الكود قبل الاستيراد.");

                    var account = matches[0];
                    if (!account.IsActive)
                        Issue(plan, r.RowNumber, d.Ref, "inactive_account",
                            $"الحساب {code} معطّل — إن كان حساباً من الشجرة القديمة فوجّهه إلى كود موحّد في ورقة الحسابات.");
                    else if (!account.IsPostable)
                        Issue(plan, r.RowNumber, d.Ref, "unpostable_account",
                            $"الحساب {code} ({account.Name}) غير قابل للتقييد (حساب وسيط في الشجرة).");
                }

                if (Math.Abs(d.Debit - d.Credit) > 0.01m)
                    Issue(plan, d.FirstRow, d.Ref, "unbalanced",
                        $"قيد غير متوازن: مدين {d.Debit:N2} ≠ دائن {d.Credit:N2} (الفرق {d.Debit - d.Credit:N2}).");
            }

            var already = await ExistingImportRefsAsync(drafts.Select(d => d.ImportRef).ToList());

            plan.EntryCount = drafts.Count;
            plan.LineCount = drafts.Sum(d => d.Rows.Count);
            var skipNotices = 0;
            foreach (var d in drafts)
            {
                d.AlreadyImported = already.Contains(d.ImportRef);
                if (d.AlreadyImported)
                {
                    plan.WillSkip++;
                    // إعادة استيراد ملف كامل حالة عادية: تحذير واحد بعد 20 قيداً بدل آلاف الأسطر.
                    if (skipNotices++ < 20)
                        Issue(plan, d.FirstRow, d.Ref, "existing_ref",
                            "هذا القيد مستورد سابقاً في نفس الدفعة — سيُتخطى عند التطبيق (لا تكرار).", "Warning");
                    continue;
                }
                plan.WillCreate++;
                plan.TotalDebit += d.Debit;
                plan.TotalCredit += d.Credit;
            }
            if (skipNotices >= 20)
                Issue(plan, 0, null, "existing_ref_summary",
                    $"{plan.WillSkip} قيداً منها مستورد سابقاً في هذه الدفعة وستُتخطّى كلها.", "Warning");

            plan.Preview.AddRange(drafts.Take(50).Select(d => new LedgerImportEntryPreview
            {
                Ref = d.Ref,
                ImportRef = d.ImportRef,
                Date = d.Date ?? DateTime.MinValue,
                Description = d.Description,
                Lines = d.Rows.Count,
                Debit = d.Debit,
                Credit = d.Credit,
                AlreadyImported = d.AlreadyImported
            }));

            plan.CanApply = plan.ErrorCount == 0 && plan.WillCreate > 0;
            if (plan.WillCreate == 0 && plan.ErrorCount == 0)
                Issue(plan, 0, null, "nothing_new",
                    "كل قيود الملف مستوردة سابقاً في هذه الدفعة — لا شيء يُضاف.", "Warning");

            plan.NewAccounts.Sort();
            return plan;
        }

        public async Task<LedgerImportResult> ApplyAsync(LedgerImportDocument doc, string batch,
            bool createMissingAccounts, string user)
        {
            var plan = await AnalyzeAsync(doc, batch, createMissingAccounts);
            if (plan.ErrorCount > 0)
            {
                var first = plan.Issues.Where(i => i.Severity == "Error").Take(15)
                    .Select(i => (i.Row > 0 ? $"سطر {i.Row}: " : "") + i.Message);
                throw new LedgerImportException(
                    $"الاستيراد موقوف: {plan.ErrorCount} خطأ. أصلحها ثم أعد المعاينة — " + string.Join(" | ", first));
            }
            if (plan.WillCreate == 0)
                return new LedgerImportResult { Batch = plan.Batch, SkippedExisting = plan.WillSkip };

            var drafts = Group(plan.Batch, doc, out _)
                .Where(d => d.ImportRef.Length <= MaxReferenceLength)
                .ToList();
            var already = await ExistingImportRefsAsync(drafts.Select(d => d.ImportRef).ToList());
            drafts = drafts.Where(d => !already.Contains(d.ImportRef)).ToList();

            var result = new LedgerImportResult { Batch = plan.Batch, SkippedExisting = already.Count };

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                if (createMissingAccounts && plan.NewAccounts.Count > 0)
                {
                    var maxSort = await _context.Accounts.CountAsync();
                    foreach (var code in plan.NewAccounts)
                    {
                        var spec = doc.AccountsByCode.TryGetValue(code, out var s) ? s : null;
                        _context.Accounts.Add(new Account
                        {
                            Code = code,
                            Name = string.IsNullOrWhiteSpace(spec?.Name)
                                ? code + " (مستورد — يعاد تسميته من دليل الحسابات)"
                                : Truncate(spec.Name, 200),
                            Type = string.IsNullOrWhiteSpace(spec?.Type) ? TypeFromCode(code) : spec.Type,
                            IsPostable = true,
                            IsActive = true,
                            Level = 1,
                            SortOrder = ++maxSort,
                            CreatedAt = DateTime.Now
                        });
                    }
                    result.CreatedAccounts = plan.NewAccounts.Count;
                    await _context.SaveChangesAsync();
                }

                // الكود لا الـ Id: جدول الأكواد في قاعدة ShamTechPOS القديمة يعيد ترقيم
                // الحسابات حسب ترتيب الإقلاع، فالربط بالـ Id ينقل أرصدة إلى حسابات خاطئة.
                var allAccounts = await _context.Accounts.ToListAsync();
                var accountIds = allAccounts
                    .GroupBy(a => (a.Code ?? "").Trim())
                    .ToDictionary(g => g.Key, g => g.First().Id);

                foreach (var d in drafts)
                {
                    var entry = new JournalEntry
                    {
                        ReferenceNumber = d.ImportRef,
                        Date = d.Date ?? DateTime.Now,
                        Description = Truncate(d.Description ?? "", 300),
                        CreatedBy = Truncate(user ?? "import", 80)
                    };
                    foreach (var r in d.Rows)
                    {
                        if (!accountIds.TryGetValue(doc.Resolve(r.AccountCode), out var accountId))
                            throw new LedgerImportException(
                                $"الحساب {doc.Resolve(r.AccountCode)} اختفى بين المعاينة والتطبيق — أعد المعاينة.");
                        entry.Lines.Add(new JournalEntryLine
                        {
                            AccountId = accountId,
                            Debit = Math.Round(r.Debit, 2),
                            Credit = Math.Round(r.Credit, 2)
                        });
                    }
                    _context.JournalEntries.Add(entry);
                    result.CreatedEntries++;
                    result.CreatedLines += entry.Lines.Count;
                    result.TotalDebit += entry.Lines.Sum(l => l.Debit);
                    if (result.SampleRefs.Count < 10) result.SampleRefs.Add(d.ImportRef);

                    // تفريغ الدُفعات داخل نفس المعاملة: دفتر كامل من LocalPOS ~7 آلاف قيد،
                    // والحفظ مرة واحدة يبني_statement ضخيماً ويستهلك الذاكرة بلا أي فائدة أمان.
                    if (result.CreatedEntries % 1000 == 0) await _context.SaveChangesAsync();
                }

                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            // الأرصدة المخزّنة تُعاد من القيود نفسها: أدقّ من تجميعها سطراً سطراً أثناء الاستيراد.
            await _accounting.RecalculateAccountBalancesAsync();

            await _audit.Log("Import", "Ledger", 0,
                $"batch={plan.Batch} entries={result.CreatedEntries} lines={result.CreatedLines} " +
                $"skipped={result.SkippedExisting} accounts={result.CreatedAccounts} by={user}");

            return result;
        }

        public async Task<LedgerImportResult> UndoAsync(string batch, string user)
        {
            batch = (batch ?? "").Trim();
            if (string.IsNullOrEmpty(batch) || !BatchPattern.IsMatch(batch))
                throw new LedgerImportException("اسم الدفعة غير صالح، والاستيراد لا يتراجع بدفعة غامضة.");

            var prefix = PrefixFor(batch);
            var ids = await _context.JournalEntries
                .Where(e => e.ReferenceNumber != null && e.ReferenceNumber.StartsWith(prefix))
                .Select(e => e.Id)
                .ToListAsync();

            var result = new LedgerImportResult { Batch = batch, DeletedEntries = ids.Count };
            if (ids.Count == 0) return result;

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                await _context.JournalEntryLines.Where(l => ids.Contains(l.JournalEntryId)).ExecuteDeleteAsync();
                await _context.JournalEntries.Where(e => ids.Contains(e.Id)).ExecuteDeleteAsync();
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            await _accounting.RecalculateAccountBalancesAsync();

            await _audit.Log("ImportUndo", "Ledger", 0,
                $"batch={batch} entries={ids.Count} by={user}");
            return result;
        }

        // ============================ مساعدات ============================

        private List<Draft> Group(string batch, LedgerImportDocument doc, out List<LedgerImportIssue> orphans)
        {
            var drafts = new List<Draft>();
            var byRef = new Dictionary<string, Draft>(StringComparer.Ordinal);
            var prefix = PrefixFor(batch);
            orphans = new List<LedgerImportIssue>();

            foreach (var row in doc.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.Ref))
                {
                    orphans.Add(new LedgerImportIssue
                    {
                        Row = row.RowNumber,
                        Message = "سطر بلا مرجع — القيود تُجمَّع بالمرجع."
                    });
                    continue;
                }

                if (!byRef.TryGetValue(row.Ref, out var draft))
                {
                    draft = new Draft
                    {
                        Ref = row.Ref,
                        ImportRef = prefix + row.Ref,
                        Description = row.Description,
                        FirstRow = row.RowNumber
                    };
                    byRef[row.Ref] = draft;
                    drafts.Add(draft);
                }
                else if (string.IsNullOrEmpty(draft.Description))
                {
                    draft.Description = row.Description;
                }

                draft.Rows.Add(row);
                // تاريخ القيد يُحسم هنا لا في المعاينة: التطبيق يعيد التجميع على مسودات
                // جديدة، ولو بقي التاريخ معلَّق على مسودة المعاينة لَوُسم كل مستورد بيومه.
                if (draft.Date == null) draft.Date = row.Date;
            }
            return drafts;
        }

        private async Task<HashSet<string>> ExistingImportRefsAsync(List<string> refs)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var chunk in Chunk(refs.Distinct().ToList(), 500))
            {
                var hits = await _context.JournalEntries
                    .Where(e => e.ReferenceNumber != null && chunk.Contains(e.ReferenceNumber))
                    .Select(e => e.ReferenceNumber)
                    .ToListAsync();
                foreach (var hit in hits) found.Add(hit);
            }
            return found;
        }

        private static IEnumerable<List<T>> Chunk<T>(List<T> items, int size)
        {
            for (int i = 0; i < items.Count; i += size)
                yield return items.GetRange(i, Math.Min(size, items.Count));
        }

        private static void Issue(LedgerImportPlan plan, int row, string reference, string code, string message,
            string severity = "Error")
        {
            plan.Issues.Add(new LedgerImportIssue
            {
                Row = row,
                Ref = reference,
                Code = code,
                Message = message,
                Severity = severity
            });
        }

        /// <summary>دليل الأكواد الموحّد: 1 أصول، 2 خصوم، 3 حقوق ملكية، 4 إيرادات، 5/6 مصروفات.</summary>
        private static string TypeFromCode(string code)
        {
            switch ((code ?? "").TrimStart().FirstOrDefault())
            {
                case '1': return "Asset";
                case '2': return "Liability";
                case '3': return "Equity";
                case '4': return "Revenue";
                default: return "Expense";
            }
        }

        private static string Truncate(string s, int max) =>
            string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max);
    }
}
