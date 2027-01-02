using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// محرك القيد المزدوج — منقول من ShamTechPOS (LocalPOS) 1.4.4 وفُصِل على مخطط ShamSTC.
    /// القواعد الأساسية:
    ///  - لا قيد إلا متوازن (مدين = دائن ± 0.01).
    ///  - القيود غير قابلة للتعديل أو الحذف بعد الترحيل.
    ///  - CurrentBalance يُحدَّث عند كل ترحيل ويُعاد احتسابه من القيود عند الإقلاع.
    /// </summary>
    public class AccountingService
    {
        private readonly AppDbContext _context;

        public AccountingService(AppDbContext context)
        {
            _context = context;
        }

        /// <summary>دليل الحسابات الموحّد — نفس أكواد ShamTechPOS + 4103 لإيرادات اشتراكات الإنترنت.</summary>
        public static readonly (string Code, string Name, string Type)[] DefaultChart =
        {
            ("1101", "الصندوق / النقدية", "Asset"),
            ("1102", "البنك / الحسابات البنكية", "Asset"),
            ("1103", "صندوق الدولار", "Asset"),
            ("1104", "محفظة شام كاش بالليرة", "Asset"),
            ("1105", "محفظة شام كاش بالدولار", "Asset"),
            ("1201", "المخزون السلعي", "Asset"),
            ("1301", "الأصول الثابتة", "Asset"),
            ("1302", "مجمع إهلاك الأصول الثابتة", "Asset"),
            ("1401", "الذمم المدينة (العملاء)", "Asset"),
            ("1402", "ذمم الموظفين / عجز الصندوق", "Asset"),
            ("1501", "فروقات جرد المخزون", "Asset"),
            ("2101", "الموردون (ذمم دائنة)", "Liability"),
            ("2201", "مصروفات مستحقة", "Liability"),
            ("3101", "رأس المال", "Equity"),
            ("3201", "الأرباح المحتجزة", "Equity"),
            ("4101", "إيرادات المبيعات", "Revenue"),
            ("4102", "إيرادات خدمات وتركيب", "Revenue"),
            ("4103", "إيرادات اشتراكات الإنترنت", "Revenue"),
            ("4201", "إيرادات أخرى", "Revenue"),
            ("4202", "زيادة الصندوق (فروقات نقدية)", "Revenue"),
            ("4301", "خصم مسموح به / مردودات مبيعات", "Revenue"),
            ("5101", "تكلفة البضاعة المباعة", "Expense"),
            ("5201", "مصروف الإيجار", "Expense"),
            ("5301", "مصروف الرواتب", "Expense"),
            ("5401", "مصروف الإهلاك", "Expense"),
            ("5501", "مصروفات عمومية وإدارية", "Expense")
        };

        /// <summary>
        /// تهيئة دليل الحسابات بأسلوب upsert: الحساب الناقص يُضاف، والاسم المختلف يُصحَّح،
        /// وحسابات الشجرة القديمة ذات الأكواد الشَرطية (1-1-1...) تُعطَّل ولا تُحذف.
        /// </summary>
        public async Task InitializeDefaultChartOfAccountsAsync()
        {
            var existing = await _context.Accounts.ToListAsync();
            var existingCodes = existing.Select(a => a.Code).ToHashSet();
            var canonicalCodes = DefaultChart.Select(a => a.Code).ToHashSet();

            bool changed = false;
            for (int i = 0; i < DefaultChart.Length; i++)
            {
                var def = DefaultChart[i];
                var acc = existing.FirstOrDefault(a => a.Code == def.Code);
                if (acc == null)
                {
                    _context.Accounts.Add(new Account
                    {
                        Code = def.Code,
                        Name = def.Name,
                        Type = def.Type,
                        IsPostable = true,
                        IsActive = true,
                        OpeningBalance = 0,
                        CurrentBalance = 0,
                        Level = 1,
                        SortOrder = i,
                        CreatedAt = DateTime.Now
                    });
                    changed = true;
                }
                else if (acc.Name != def.Name)
                {
                    acc.Name = def.Name;
                    changed = true;
                }
            }

            // تعطيل شجرة الحسابات القديمة (أكواد شرطية) — تعطيل وليس حذف، حفاظاً على أي مرجع قديم
            foreach (var acc in existing.Where(a => a.Code != null && a.Code.Contains('-') && a.IsActive))
            {
                acc.IsActive = false;
                acc.IsPostable = false;
                changed = true;
            }

            if (changed) await _context.SaveChangesAsync();

            // إعادة ربط الصناديق النقدية بالحسابات الموحّدة + إنشاء صندوق الدولار
            var boxes = await _context.CashBoxes.ToListAsync();
            var cash = await _context.Accounts.FirstOrDefaultAsync(a => a.Code == "1101");
            var bank = await _context.Accounts.FirstOrDefaultAsync(a => a.Code == "1102");

            foreach (var box in boxes)
            {
                if (box.Code == "CASH" && cash != null && box.AccountId != cash.Id)
                {
                    box.AccountId = cash.Id;
                    changed = true;
                }
                if (box.Code == "BANK" && bank != null && box.AccountId != bank.Id)
                {
                    box.AccountId = bank.Id;
                    changed = true;
                }
            }

            if (await _context.CashBoxes.AllAsync(b => b.Code != "USD"))
            {
                _context.CashBoxes.Add(new CashBox
                {
                    Code = "USD",
                    Name = "صندوق الدولار",
                    Currency = "USD",
                    AccountId = (await _context.Accounts.FirstOrDefaultAsync(a => a.Code == "1103"))?.Id,
                    Balance = 0,
                    IsActive = true,
                    CreatedAt = DateTime.Now
                });
                changed = true;
            }

            // محفظتا الشام كاش: الدليلُ أُنشئ في هذه الجلسة، فما كان لمُرقّي الـ SQL
            // أن يبصره عند إقلاع قاعدةٍ جديدة — والصندوق بلا حسابٍ يرسو فيه مالٌ ضائع.
            foreach (var (code, name, accCode) in new[]
            {
                ("SHAMCASH", "محفظة الشام كاش بالليرة", "1104"),
                ("SHAMCASH-USD", "محفظة الشام كاش بالدولار", "1105"),
            })
            {
                var box = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Code == code);
                if (box != null) continue;
                _context.CashBoxes.Add(new CashBox
                {
                    Code = code,
                    Name = name,
                    Currency = code == "SHAMCASH-USD" ? "USD" : "SYP",
                    AccountId = (await _context.Accounts.FirstOrDefaultAsync(a => a.Code == accCode))?.Id,
                    Balance = 0,
                    IsActive = true,
                    Notes = "نقدٌ إلكتروني: ما في التطبيق لا ما في الجيب",
                    CreatedAt = DateTime.Now
                });
                changed = true;
            }

            if (changed) await _context.SaveChangesAsync();
        }

        /// <summary>
        /// أحدث سعر صرف فعّال لعملة. صفرٌ يعني لا سجلّ، ولا يعني أبداً «قيّم الوحدة
        /// بواحدة»: caller مسؤولٌ أن يرفض أو يسأل.
        /// </summary>
        public async Task<decimal> LatestRateAsync(string currency, DateTime? asOf = null)
        {
            var cur = Helpers.InvoiceCurrency.Normalize(currency);
            if (cur == Helpers.InvoiceCurrency.Base) return 1m;
            // السعرُ اليومي يُخزَّن ظهراً، فلو قورن باللحظة لَرُفضت كلُ فاتورةِ صباحٍ
            // بأنها «بلا سعر صرف»، ولُدفع الموظّف لتسجيل سعرين في اليوم. اليومُ كلُّه سعرٌ واحد.
            var endOfDay = (asOf ?? DateTime.Now).Date.AddDays(1);
            return await _context.ExchangeRates
                .Where(r => r.Currency == cur && r.EffectiveDate < endOfDay)
                .OrderByDescending(r => r.EffectiveDate)
                .Select(r => r.Rate)
                .FirstOrDefaultAsync();
        }

        /// <summary>
        /// إعادة احتساب الأرصدة المخزّنة لكل حساب من القيود الفعلية.
        /// يحمي التقارير التي تعتمد CurrentBalance من أي انحراف.
        /// </summary>
        public async Task RecalculateAccountBalancesAsync()
        {
            var accounts = await _context.Accounts.ToListAsync();
            var sums = await _context.JournalEntryLines
                .GroupBy(l => l.AccountId)
                .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.Debit), Credit = g.Sum(x => x.Credit) })
                .ToListAsync();

            var map = sums.ToDictionary(s => s.AccountId);
            foreach (var account in accounts)
            {
                var t = map.GetValueOrDefault(account.Id);
                decimal debit = t?.Debit ?? 0;
                decimal credit = t?.Credit ?? 0;

                account.CurrentBalance = Math.Round(BalanceOf(account.Code, account.Type, debit, credit), 2);
            }

            await _context.SaveChangesAsync();
        }

        /// <summary>اتجاه الرصيد: أصل/مصروف مدين، غير ذلك دائن، مع الحسابات المضادة.</summary>
        private static decimal BalanceOf(string code, string type, decimal debit, decimal credit)
        {
            if (code == "1302") return credit - debit;   // مجمع الإهلاك: طبيعة دائنة
            if (code == "4301") return debit - credit;   // مردودات/خصم: طبيعة مدينة

            return type is "Asset" or "Expense" or "Cost"
                ? debit - credit
                : credit - debit;
        }

        /// <summary>
        /// تطبيق أثر القيد مع معالجة خاصة للحسابات المضادة (Contra)
        /// 1302 مجمع الإهلاك: طبيعة دائنة — 4301 مردودات/خصم: طبيعة مدينة
        /// </summary>
        private static void ApplyBalanceChange(Account account, decimal debit, decimal credit)
        {
            account.CurrentBalance = Math.Round(account.CurrentBalance + BalanceOf(account.Code, account.Type, debit, credit), 2);
        }

        public async Task<JournalEntry> PostJournalEntryAsync(
            string description,
            Dictionary<string, decimal> debits,
            Dictionary<string, decimal> credits,
            DateTime? entryDate = null,
            string createdBy = null,
            string referenceNumber = null)
        {
            var entry = new JournalEntry
            {
                Description = description,
                Date = entryDate ?? DateTime.Now,
                ReferenceNumber = referenceNumber ?? $"JE-{DateTime.Now:yyyyMMddHHmmssfff}",
                CreatedBy = createdBy
            };

            decimal totalDebit = 0, totalCredit = 0;
            // قاموس لا قائمة: الحساب نفسه قد يمرّ مرّتين (مدين ودائن)، والأصل المحفوظ
            // هو أول ما يُلتقط وإلا أُعيد إلى نصف التشخيص.
            var touched = new Dictionary<int, (Account Account, decimal Before)>();

            void Mark(Account account)
            {
                if (!touched.ContainsKey(account.Id)) touched[account.Id] = (account, account.CurrentBalance);
            }

            try
            {
                // الحسابات تُقرأ رحلةً واحدة: كل سطرٍ في القيد كان يسأل القاعدة عن حسابه
                // باسمه، فقيودُ فاتورةٍ مركّبة أو ترحيلُ صندوقٍ بالآلاف تمشي سفراً لكل
                // طرف. القراءة تتعقّب الصفوف لأن الرصيد يُعدَّل عليها ويُحفظ معها.
                var codes = debits.Where(x => x.Value > 0).Select(x => x.Key)
                    .Concat(credits.Where(x => x.Value > 0).Select(x => x.Key))
                    .Distinct().ToList();
                var byCode = (await _context.Accounts.Where(a => codes.Contains(a.Code)).ToListAsync())
                    .GroupBy(a => a.Code).ToDictionary(g => g.Key, g => g.First());

                Account Require(string code)
                {
                    var account = byCode.TryGetValue(code, out var found) ? found
                        : throw new Exception($"الحساب رقم {code} غير موجود في دليل الحسابات");
                    if (!account.IsActive)
                        throw new Exception($"الحساب {account.Code} ({account.Name}) معطّل ولا يمكن التقييد عليه");
                    return account;
                }

                foreach (var d in debits.Where(x => x.Value > 0))
                {
                    var account = Require(d.Key);
                    var amount = Math.Round(d.Value, 2);
                    entry.Lines.Add(new JournalEntryLine { AccountId = account.Id, Debit = amount, Credit = 0 });
                    totalDebit += amount;
                    Mark(account);
                    ApplyBalanceChange(account, amount, 0);
                }

                foreach (var c in credits.Where(x => x.Value > 0))
                {
                    var account = Require(c.Key);
                    var amount = Math.Round(c.Value, 2);
                    entry.Lines.Add(new JournalEntryLine { AccountId = account.Id, Debit = 0, Credit = amount });
                    totalCredit += amount;
                    Mark(account);
                    ApplyBalanceChange(account, 0, amount);
                }

                if (Math.Abs(totalDebit - totalCredit) > 0.01m)
                    throw new Exception($"القيد غير متوازن! المدين ({totalDebit:N2}) ≠ الدائن ({totalCredit:N2}).");
                if (totalDebit == 0 && totalCredit == 0)
                    throw new Exception("لا يمكن ترحيل قيد بقيمة صفر.");

                _context.JournalEntries.Add(entry);
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                // الأرصدة عيّنات في الذاكرة لا صفوف محروقة: الحفظ الفاشل لا يرجعها
                // وحده، وأي حفظ لاحق في نفس الطلب كان يكتب المشخّص منها.
                RestoreBalances(touched);
                _context.JournalEntries.Remove(entry);

                // الفهرس الفريد هو الحاجز، لا AnyAsync قبل الإدراج: رحلتان متزامنتان
                // بالمرجع نفسه كانتا تمرّان بينهما. الرسالة عربية بدل نص MySQL.
                if (IsDuplicateReference(ex))
                    throw new Exception($"مرجع القيد «{entry.ReferenceNumber}» مرحَّل من قبل — القيد لا يُكرَّر");
                throw;
            }
            catch
            {
                RestoreBalances(touched);
                throw;
            }
            return entry;
        }

        private static void RestoreBalances(Dictionary<int, (Account Account, decimal Before)> touched)
        {
            foreach (var (account, before) in touched.Values) account.CurrentBalance = before;
        }

        private static bool IsDuplicateReference(DbUpdateException ex) =>
            (ex.InnerException?.Message ?? ex.Message).Contains("Duplicate", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// عكس قيد قائم بمرجعه بقيد جديد معاكس، لا بمحوه: اليومية تبقى مقروءة وتُظهر
        /// أن الوثيقة لُغيت، والأرصدة تُصحَّح بالمحرك نفسه. مرجع العكس ثابت
        /// (AUTO-REV-&lt;reference&gt;) فيصير الطلب الثاني لاغياً بدل قيد مكرّر.
        /// يرجع false إن لم يكن للقيد أثر أو كان معكوساً من قبل — ولا يرمي استثناءً
        /// على غياب القيد، لأن من يُلغي وثيقة قديمة لا يجب أن يُرفض.
        /// </summary>
        public async Task<bool> ReverseEntryAsync(string referenceNumber, string description, string createdBy)
        {
            if (string.IsNullOrWhiteSpace(referenceNumber)) return false;

            var reversedReference = $"AUTO-REV-{referenceNumber}";
            if (await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == reversedReference))
                return false;

            var lines = await _context.JournalEntryLines
                .Where(l => l.JournalEntry.ReferenceNumber == referenceNumber)
                .Select(l => new { Code = l.Account.Code, l.Debit, l.Credit })
                .ToListAsync();
            if (lines.Count == 0) return false;

            var debits = lines.GroupBy(l => l.Code)
                .ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Credit), 2));
            var credits = lines.GroupBy(l => l.Code)
                .ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Debit), 2));

            await PostJournalEntryAsync(description, debits, credits, DateTime.Now, createdBy, reversedReference);
            return true;
        }

        /// <summary>
        /// الأرصدة الافتتاحية قيودٌ لا أرقام في عمود زينة: الميزان واليومية وقائمة
        /// الدخل تُحسب من سطور القيود وحدها، فرصيد افتتاحي بلا قيد لا يظهر في مكان.
        /// كل حساب يُرحَّل الفرق بين رصده المدوَّن وما رحّله الدفتر فعلاً، بمقابل
        /// رأس المال، فالطلب الثاني لا يزيد شيئاً (الفرق صار صفراً) والتعديل يُتمّ.
        /// المرجع OPEN-&lt;code&gt; ثم OPEN-&lt;code&gt;-2… لإبقاء كل قيد فريداً ومقروءاً.
        /// </summary>
        public async Task<List<OpeningBalancePosting>> PostOpeningBalancesAsync(string createdBy = null, int? accountId = null)
        {
            var all = await _context.Accounts
                .Where(a => a.IsActive && a.IsPostable)
                .OrderBy(a => a.Code)
                .ToListAsync();

            // المقابل من الدليل كامل لا من نطاق الحساب المطلوب، وإلا صار حسابٌ مفصول
            // عن قائمته بلا رأس مال فيُرحَّل إلى 3201 خطأً.
            var contra = all.FirstOrDefault(a => a.Code == OpeningContraCode)
                ?? all.FirstOrDefault(a => a.Code == "3201")
                ?? throw new Exception("لا يوجد حساب مقابل للأرصدة الافتتاحية (3101 رأس المال أو 3201 الأرباح المحتجزة)");
            var accounts = accountId.HasValue ? all.Where(a => a.Id == accountId.Value).ToList() : all;

            var journalized = await _context.JournalEntryLines
                .Where(l => l.JournalEntry.ReferenceNumber.StartsWith("OPEN-"))
                .GroupBy(l => l.AccountId)
                .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.Debit), Credit = g.Sum(x => x.Credit) })
                .ToListAsync();
            var postedRefs = (await _context.JournalEntries
                .Where(e => e.ReferenceNumber.StartsWith("OPEN-"))
                .Select(e => e.ReferenceNumber).ToListAsync()).ToHashSet();

            var results = new List<OpeningBalancePosting>();
            // التصفيرُ لا بدَّ أن يمرَّ: حسابٌ رصيدُهُ المدوَّنُ صفرٌ لكنَّ الدفترَ يحملُ لهُ
            // قسماً افتتاحيّاً فرقُهُ سالبٌ، فاكتفاءٌ بأصحابِ الأرصدةِ غيرِ الصفريةِ يُبقي القيدَ شاخصاً.
            foreach (var account in accounts.Where(a => a.Code != contra.Code
                && (Math.Round(a.OpeningBalance, 2) != 0 || journalized.Any(j => j.AccountId == a.Id))))
            {
                var sum = journalized.FirstOrDefault(j => j.AccountId == account.Id);
                var inLedger = BalanceOf(account.Code, account.Type, sum?.Debit ?? 0, sum?.Credit ?? 0);
                var delta = Math.Round(account.OpeningBalance - inLedger, 2);
                if (delta == 0) continue;

                var amount = Math.Abs(delta);
                // موجب للرصيد الطبيعي: يزيد جانبه؛ وسالب: ينقصه فيُرحَّل من الجهة المقابلة.
                var debitSide = (delta > 0) == IsDebitNatured(account.Code, account.Type);

                var debits = new Dictionary<string, decimal>();
                var credits = new Dictionary<string, decimal>();
                if (debitSide)
                {
                    debits[account.Code] = amount;
                    credits[contra.Code] = amount;
                }
                else
                {
                    credits[account.Code] = amount;
                    debits[contra.Code] = amount;
                }

                var reference = NextOpeningReference(account.Code, postedRefs);
                postedRefs.Add(reference);
                await PostJournalEntryAsync(
                    (reference == $"OPEN-{account.Code}" ? "رصيد افتتاحي — " : "تعديل رصيد افتتاحي — ")
                        + $"{account.Code} {account.Name}",
                    debits, credits, DateTime.Now, createdBy ?? "system:opening", reference);

                results.Add(new OpeningBalancePosting
                {
                    Code = account.Code,
                    Name = account.Name,
                    Amount = delta,
                    Side = debitSide ? "Debit" : "Credit",
                    Reference = reference
                });
            }

            return results;
        }

        private const string OpeningContraCode = "3101";

        private static string NextOpeningReference(string code, HashSet<string> taken)
        {
            var stem = $"OPEN-{code}";
            if (!taken.Contains(stem)) return stem;
            int n = 2;
            while (taken.Contains($"{stem}-{n}")) n++;
            return $"{stem}-{n}";
        }

        /// <summary>طبيعة الرصيد: أصل/مصروف مدين، والباقي دائن — ما عدا الحسابات المضادة.</summary>
        private static bool IsDebitNatured(string code, string type) =>
            code == "1302" ? false : code == "4301" ? true : type is "Asset" or "Expense" or "Cost";

        public static decimal CalculateWeightedAverageCost(decimal oldQty, decimal oldCost, decimal newQty, decimal newCost)
        {
            if (oldQty + newQty <= 0) return newCost;
            return Math.Round(((oldQty * oldCost) + (newQty * newCost)) / (oldQty + newQty), 4);
        }

        /// <summary>
        /// مدخل للمخزون يعيد متوسط التكلفة المرجّح، لا سعر آخر فاتورة: بالأخير كان
        /// شراء قطعة واحدة بسعر مرتفع يُقيّم كل المخزون القائم بها، فتُرحَّل تكلفة
        /// المبيعات مبالغاً فيها وتُنقص أرباح الفترة بلا سبب.
        ///
        /// الوعاءُ رقمٌ واحدٌ بعملةِ البطاقةِ: السطرُ يدخلُهُ مُترجَماً لا خاماً، لأنَّ
        /// ليرةَ بطاقةٍ قديمةٍ ودولارَ فاتورةٍ لو جُمِعا لَأعطَيا متوسطاً لا يساوي عملةً
        /// واحدةً، والخطأُ لا يظهرُ حتى يبيعَ أحدٌ بخسارةٍ لا يفسّرها أحدٌ. ولا يُترجَمُ
        /// رقمٌ بلا سوقٍ: الرفضُ سابقٌ على الكتابةِ، فلا يبقى الوعاءُ نصفَ مصحَّحٍ.
        /// </summary>
        public static CostWriteBasis ApplyReceiptCost(Product product, decimal inQty, decimal unitCost,
            string unitCostCurrency, decimal liraPerUnit)
        {
            if (product == null || inQty <= 0 || unitCost < 0) return CostWriteBasis.Rejected;

            var cost = Helpers.GoodsPricing.ConvertPrice(unitCost, unitCostCurrency,
                Helpers.GoodsPricing.Effective(product.PriceCurrency), liraPerUnit);

            // الكمية السالبة (بيع قبل تسجيل الشراء) وزنٌ لا وجود له: دخولها في
            // المتوسط يقسم القيمة على عدد أقل فترتفع التكلفة بلا سبب.
            var oldQty = Math.Max(0, product.Quantity);
            // صفر مع مخزون قائم يعني "غير مدوَّنة" لا "مجّانية": خلطها بالمتوسط
            // ينصف سعر الفاتورة ويُرجع تكلفة أقل من الواقع.
            if (oldQty == 0 || product.CostPrice <= 0)
            {
                product.CostPrice = cost;
                // الوعاءُ فارغٌ أو بلا ثمنٍ: الرقمُ كلُّهُ من المستندِ، فلا باقٍ يُرجَّحُ
                // بباقيٍ لا مستندَ لهُ — ومن سواهما «متوسطاً» جوَّزَ يقيناً لم يدخلْ وعاءً.
                return CostWriteBasis.TookNewPool;
            }
            product.CostPrice = CalculateWeightedAverageCost(oldQty, product.CostPrice, inQty, cost);
            return CostWriteBasis.Averaged;
        }

        /// <summary>
        /// إخراج صافٍ (حذف فاتورة شراء) بالطرح من وعاء المتوسط نفسه، بعد أن كانت
        /// الكمية خُصمت من product.Quantity: الوعاء = (الباقي + المُخرَج) × المتوسط
        /// الجاري، والباقي يُعاد توزيعه عليه. فإذا لم يبقَ مخزون أو لم تكفِ القيمة —
        /// لأن تكلفة الشراء خرجت مع بيع قبل الحذف — بقي المتوسط كما هو، واختراع رقم
        /// أصغر من الصفر أكذب من ترك القديم.
        ///
        /// والمُخرَجُ يُطرحُ بعملةِ الوعاءِ: ليرةُ فاتورةٍ قديمةٍ تُطرحُ من وعاءٍ صارَ
        /// دولاراً تُنقصُهُ إلى السالبِ فلا يتحرَّكُ المتوسطُ إطلاقاً — حركةٌ عُكِسَتْ في
        /// الرفِّ وبقيتْ في البطاقةِ.
        /// </summary>
        public static CostWriteBasis ApplyRemovalCost(Product product, decimal outQty, decimal unitCost,
            string unitCostCurrency, decimal liraPerUnit)
        {
            if (product == null || outQty <= 0 || product.Quantity <= 0) return CostWriteBasis.Rejected;

            var cost = Helpers.GoodsPricing.ConvertPrice(unitCost, unitCostCurrency,
                Helpers.GoodsPricing.Effective(product.PriceCurrency), liraPerUnit);

            var pooled = (product.Quantity + outQty) * product.CostPrice - outQty * cost;
            if (pooled <= 0) return CostWriteBasis.Rejected;
            product.CostPrice = Math.Round(pooled / product.Quantity, 4);
            // وعاءُ البطاقةِ الحاليُّ هوَ صاحبُ الفضلِ هنا، لا فاتورةٌ تُعكَسُ: ومن جعلَ
            // العكسَ ترقيةً لليقينِ رقى بطاقةً مجهولةً بمجردِ حذفِ مستندٍ عنها.
            return CostWriteBasis.Averaged;
        }

        /// <summary>
        /// سعرُ ترجمةِ رقمٍ من عملةِ المستندِ المحفوظةِ إلى عملةِ البطاقةِ يومَ نُقضَ
        /// المستندُ (إلغاءُ فاتورةٍ، حذفُ مشترياتٍ): لقطةُ السطرِ إن كانَ المستندُ
        /// أجنبياً وقد خُتِمَ على سعرٍ — فهوَ ما دُفِعَ فعلاً؛ وسوقُ تاريخِ المستندِ إن
        /// لم تكنْ لقطةٌ أو كانَ المستندُ ليرياً لا يحملُ سعرَ دولارٍ. تغييرُ العملةِ على
        /// البطاقةِ بعدَ التوقيعِ لا يُلغي ما وُقِّعَ، ولكنْ يُسألُ ما يساويهِ اليومَ في
        /// وعاءِ البطاقةِ — بسعرِ ذلكَ التاريخِ لا بسعرِ هذهِ اللحظةِ.
        ///
        /// صفرُ السوقِ رفضٌ مسمّى: بلا سوقٍ لذلكَ اليومِ لا تُترجَمُ الليرةُ، ومن رَجَمَ
        /// واحداً فقدْ قيّمَ بضاعةً بعُشرِ كلفتِها في كلِّ بطاقةٍ دولاريَةٍ.
        /// </summary>
        public static async Task<decimal> TranslationRateAsync(AppDbContext context,
            string lineCurrency, string cardCurrency, decimal? frozenRate, DateTime moment)
        {
            var from = Helpers.GoodsPricing.Effective(lineCurrency);
            var to = Helpers.GoodsPricing.Effective(cardCurrency);
            if (string.Equals(from, to, StringComparison.Ordinal)) return 1m;

            // سوقُ الجهةِ الأجنبيةِ لا سوقُ الدفاترِ: رفٌّ لا يُسعَّرُ إلا بالدولارِ أو
            // الليرةِ (حاجزُ بطاقةِ المادةِ)، فالطرفُ الذي يطلبُ سوقاً أحدُهما بعينِهِ.
            // ولو سُئِلَ سوقُ الليرةِ لكانَ صِفراً يرفضُ كلَّ نقضٍ.
            var market = Helpers.InvoiceCurrency.IsForeign(from) ? from : to;
            var rate = Helpers.InvoiceCurrency.IsForeign(from) ? (frozenRate ?? 0m) : 0m;
            if (rate <= 0m) rate = await GoodsShelf.RateOnAsync(context, moment, market);
            if (rate <= 0m)
                throw new Exception(
                    $"لا سعرَ صرفٍ مسجَّل بتاريخ {moment:yyyy-MM-dd} يترجمُ " +
                    $"{Helpers.GoodsPricing.Label(from)} إلى {Helpers.GoodsPricing.Label(to)} — " +
                    "سجّل سعرَ ذلكَ اليومِ من شاشةِ أسعارِ الصرفِ، أو أعِد البطاقةَ إلى عملتِها قبلَ النقضِ");
            return rate;
        }

        // ==================== الإهلاك الدوري ====================
        public async Task<object> PostPeriodicDepreciationAsync(DateTime? asOfDate = null, string createdBy = null)
        {
            var asOf = asOfDate ?? DateTime.Now;
            var assets = await _context.FixedAssets
                .Where(a => a.DepreciationRate > 0 && a.CurrentBookValue > 0)
                .ToListAsync();

            var results = new List<object>();
            decimal totalDep = 0;

            foreach (var asset in assets)
            {
                var last = asset.LastDepreciationDate ?? asset.PurchaseDate;
                int months = (asOf.Year - last.Year) * 12 + asOf.Month - last.Month;
                if (months <= 0) continue;

                decimal annualDep = asset.PurchaseCost * (asset.DepreciationRate / 100m);
                decimal amount = Math.Round((annualDep / 12m) * months, 2);
                if (amount > asset.CurrentBookValue) amount = asset.CurrentBookValue;
                if (amount <= 0) continue;

                // مدين مصروف الإهلاك | دائن مجمع الإهلاك
                await PostJournalEntryAsync(
                    $"إهلاك دوري: {asset.Name} ({months} شهر)",
                    new Dictionary<string, decimal> { { "5401", amount } },
                    new Dictionary<string, decimal> { { "1302", amount } },
                    asOf,
                    createdBy);

                asset.CurrentBookValue -= amount;
                asset.LastDepreciationDate = asOf;
                totalDep += amount;

                results.Add(new { asset.Id, asset.Name, months, amount, remainingBookValue = asset.CurrentBookValue });
            }

            if (results.Count > 0) await _context.SaveChangesAsync();

            return new { processed = results.Count, totalDepreciation = totalDep, details = results, asOfDate = asOf };
        }

        // ==================== التقارير المالية ====================

        public async Task<object> GetTrialBalanceAsync(DateTime? fromDate = null, DateTime? toDate = null)
        {
            var accounts = await _context.Accounts.OrderBy(a => a.Code).ToListAsync();
            var rows = new List<object>();
            decimal totalDebit = 0, totalCredit = 0;

            var start = fromDate?.Date;
            var endExclusive = toDate?.Date.AddDays(1);

            // المجاميع تُحسب في القاعدة لكل حساب: كانت كل سطور قيود الفترة — وكل
            // ما سبقها — تُحمَّل إلى الذاكرة ثم تُجمع حساباً حساباً في حلقة، فيصير
            // الميزان أبطأ وأثقل مع كل قيد يُرحَّل، والصفوف المئوية تُقرأ لعشرة
            // حسابات فقط.
            var periodQuery = _context.JournalEntryLines.AsNoTracking();
            if (start.HasValue) periodQuery = periodQuery.Where(l => l.JournalEntry.Date >= start.Value);
            if (endExclusive.HasValue) periodQuery = periodQuery.Where(l => l.JournalEntry.Date < endExclusive.Value);

            var period = (await periodQuery
                .GroupBy(l => l.AccountId)
                .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.Debit), Credit = g.Sum(x => x.Credit) })
                .ToListAsync())
                .ToDictionary(x => x.AccountId);

            // أرصدة ما قبل الفترة (مدين موجب)
            var opening = new Dictionary<int, decimal>();
            if (start.HasValue)
            {
                opening = (await _context.JournalEntryLines
                    .AsNoTracking()
                    .Where(l => l.JournalEntry.Date < start.Value)
                    .GroupBy(l => l.AccountId)
                    .Select(g => new { AccountId = g.Key, Signed = g.Sum(x => x.Debit - x.Credit) })
                    .ToListAsync())
                    .ToDictionary(x => x.AccountId, x => x.Signed);
            }

            foreach (var a in accounts)
            {
                var moved = period.GetValueOrDefault(a.Id);
                decimal debitSum = moved?.Debit ?? 0;
                decimal creditSum = moved?.Credit ?? 0;
                decimal signed = opening.GetValueOrDefault(a.Id) + debitSum - creditSum;

                decimal debitBalance = signed > 0 ? signed : 0;
                decimal creditBalance = signed < 0 ? -signed : 0;

                if (debitSum == 0 && creditSum == 0 && signed == 0) continue;

                rows.Add(new
                {
                    a.Code,
                    a.Name,
                    type = a.Type,
                    totalDebit = Math.Round(debitSum, 2),
                    totalCredit = Math.Round(creditSum, 2),
                    debit = Math.Round(debitBalance, 2),
                    credit = Math.Round(creditBalance, 2),
                    balance = Math.Round(signed, 2)
                });

                totalDebit += debitBalance;
                totalCredit += creditBalance;
            }

            return new
            {
                fromDate,
                toDate,
                rows,
                totalDebit = Math.Round(totalDebit, 2),
                totalCredit = Math.Round(totalCredit, 2),
                isBalanced = Math.Abs(totalDebit - totalCredit) < 0.05m
            };
        }

        public async Task<object> GetIncomeStatementAsync(DateTime? fromDate = null, DateTime? toDate = null)
        {
            var now = DateTime.Now;
            var from = fromDate?.Date ?? new DateTime(now.Year, 1, 1);
            var toExclusive = toDate?.Date.AddDays(1) ?? now.AddMinutes(1);

            // تجميع في القاعدة على ثلاث خانات بدل جلب كل سطر الإيرادات والمصاريف
            // إلى الذاكرة: الدفتر يكبر كل شهر مع الفوترة الآلية، والتقارير تُفتح لكل
            // سنة سابقة لا لأشهرها الأخيرة فقط.
            var grouped = await _context.JournalEntryLines
                .AsNoTracking()
                .Where(l => l.JournalEntry.Date >= from
                    && l.JournalEntry.Date < toExclusive
                    && (l.Account.Type == "Revenue" || l.Account.Type == "Expense" || l.Account.Type == "Cost"))
                .GroupBy(l => new { l.Account.Code, l.Account.Name, l.Account.Type })
                .Select(g => new
                {
                    g.Key.Code,
                    g.Key.Name,
                    g.Key.Type,
                    Net = g.Sum(x => x.Credit - x.Debit)
                })
                .ToListAsync();

            var revenues = grouped
                .Where(x => x.Type == "Revenue")
                .Select(x => new { x.Code, x.Name, amount = Math.Round(x.Net, 2) })
                .OrderBy(x => x.Code)
                .ToList();

            var expenses = grouped
                .Where(x => x.Type == "Expense" || x.Type == "Cost")
                .Select(x => new { x.Code, x.Name, amount = Math.Round(-x.Net, 2) })
                .OrderBy(x => x.Code)
                .ToList();

            decimal totalRevenue = revenues.Sum(r => r.amount);
            decimal totalExpenses = expenses.Sum(e => e.amount);
            decimal netIncome = totalRevenue - totalExpenses;

            // الدفترُ يسألُ عن يقينِ ما فيهِ لا عن مجموعِهِ فقط: 5101 مبنيٌّ على لقطاتِ
            // السطورِ، ولقطةٌ من بطاقةٍ لم تُسألْ قطُّ رقمٌ لا شاهدَ لهُ، وسطرٌ لا ثمنَ
            // لبطاقتِهِ لم يدخلِ الدفترَ إطلاقاً — فالصافي فوقَ هذينِ كاملُ العددِ ناقصُ
            // اليقينِ، وربحٌ يُوقَّعُ عليهِ وهوَ كذلكَ رقمٌ يُحاسبُ صاحبُهُ لا صاحبُ الرقمِ.
            // والتسميةُ تُخبِرُ بالناقصِ ولا تُجمَلُ: الشاشةُ تقرَأُ الاسمَ كما يقرَأُ
            // الميزانيُّ سطرَهُ، والفرجُ في البطاقاتِ لا في صيغةِ السؤالِ.
            var assurance = await GoodsMarginService.SummarizeAsync(_context,
                _context.SalesInvoices.Where(i => i.Date >= from && i.Date < toExclusive),
                from, toExclusive.AddTicks(-1));

            var unpricedLines = assurance.MarginUnknownLines;
            var unsignedLines = assurance.Classes
                .Where(c => c.Confidence != GoodsMarginService.Confirmed
                    && c.Confidence != GoodsMarginService.Unpriced)
                .Sum(c => c.Lines);
            var incomplete = assurance.HasSales && !assurance.IsFinal;

            var missing = new List<string>();
            if (unpricedLines > 0) missing.Add($"{unpricedLines} سطرٌ بلا ثمنِ شراءٍ");
            if (unsignedLines > 0) missing.Add($"{unsignedLines} سطرٌ بثمنٍ لم تُوقَّعْ بطاقتُهُ");
            var assuranceNote = incomplete
                ? "صافي مبدئيٌّ لا يُعتمَدُ: " + string.Join(" و", missing)
                : null;

            return new
            {
                fromDate = from,
                toDate = toExclusive.AddTicks(-1),
                revenues,
                totalRevenue,
                expenses,
                totalExpenses,
                netIncome,
                netIncomeLabel = incomplete
                    ? netIncome >= 0 ? "صافي ربح مبدئي" : "صافي خسارة مبدئية"
                    : netIncome >= 0 ? "صافي ربح" : "صافي خسارة",

                // false حينَ في الفترةِ سطرٌ بثمنٍ غيرِ موثَّقٍ أو بلا ثمنٍ: لا تُقرَأُ
                // الأرقامُ فوقَها «نهائيةً» ولا تُوقَّعُ ميزانيّةٌ وهيَ كذلكَ.
                netIncomeIsFinal = !incomplete,
                costAssuranceNote = assuranceNote,
                costConfirmedSyp = assurance.CostConfirmedSyp,
                costPendingSyp = assurance.CostPendingSyp,
                unpricedSalesLines = unpricedLines,
                unpricedSalesRevenueSyp = assurance.MarginUnknownRevenueSyp
            };
        }

        public async Task<object> GetBalanceSheetAsync(DateTime? asOfDate = null)
        {
            var accounts = await _context.Accounts.OrderBy(a => a.Code).ToListAsync();

            var assets = accounts
                .Where(a => a.Type == "Asset")
                .Select(a => new
                {
                    a.Code,
                    a.Name,
                    balance = a.Code == "1302" ? -Math.Abs(a.CurrentBalance) : a.CurrentBalance
                })
                .Where(a => a.balance != 0)
                .ToList();

            var liabilities = accounts
                .Where(a => a.Type == "Liability")
                .Select(a => new { a.Code, a.Name, balance = a.CurrentBalance })
                .Where(a => a.balance != 0)
                .ToList();

            var equity = accounts
                .Where(a => a.Type == "Equity")
                .Select(a => new { a.Code, a.Name, balance = a.CurrentBalance })
                .Where(a => a.balance != 0)
                .ToList();

            var asOfLocal = asOfDate?.Date ?? DateTime.Now.Date;
            var pl = await GetIncomeStatementAsync(new DateTime(asOfLocal.Year, 1, 1), asOfLocal);

            decimal ytdNet = (decimal)(pl.GetType().GetProperty("netIncome")?.GetValue(pl) ?? 0m);

            // والميزانيّةُ تُوقَّعُ على رقمٍ لا على «مبدئيٍّ»: إن كانَ صافيُ السنةِ مبدئيّاً
            // وجبَ أنْ يُسمَّى هُنا كما سُمِّيَ هناك، وإلا قرَأَ صاحبُ الميزانيّةِ ربحاً
            // مؤكَّداً في صفحةٍ لم تُخبِرْهُ أنَّ ثمنَ بضاعةٍ لم تُسألْ بطاقتُها بعدُ.
            var ytdIsFinal = (bool?)(pl.GetType().GetProperty("netIncomeIsFinal")?.GetValue(pl)) ?? false;
            var ytdNote = (string)pl.GetType().GetProperty("costAssuranceNote")?.GetValue(pl);

            decimal totalAssets = assets.Sum(a => a.balance);
            decimal totalLiab = liabilities.Sum(l => l.balance);
            decimal totalEquity = equity.Sum(e => e.balance) + ytdNet;

            return new
            {
                asOfDate = asOfDate ?? DateTime.Now,
                assets,
                totalAssets = Math.Round(totalAssets, 2),
                liabilities,
                totalLiabilities = Math.Round(totalLiab, 2),
                equity,
                yearToDateNetIncome = Math.Round(ytdNet, 2),
                yearToDateNetIncomeIsFinal = ytdIsFinal,
                yearToDateAssuranceNote = ytdNote,
                totalEquity = Math.Round(totalEquity, 2),
                totalLiabilitiesAndEquity = Math.Round(totalLiab + totalEquity, 2),
                isBalanced = Math.Abs(totalAssets - (totalLiab + totalEquity)) < 1.0m
            };
        }
    }

    /// <summary>ما رُحِّل من رصيد افتتاحي: حساب، فرق، جهة، ومرجع القيد.</summary>
    public class OpeningBalancePosting
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public decimal Amount { get; set; }
        public string Side { get; set; }
        public string Reference { get; set; }
    }
}
