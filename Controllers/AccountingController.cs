using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// واجهة دفتر القيد المزدوج: ترحيل قيود، التقارير المالية، الأصول الثابتة والإهلاك.
    /// كل العمليات Admin فقط، وكل عملية حساسة تُسجَّل في سجل التدقيق.
    /// </summary>
    [ApiController]
    [Route("api/accounting")]
    [Authorize(Roles = "Admin")]
    public class AccountingController : ControllerBase
    {
        private readonly AccountingService _accounting;
        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly SystemSettingService _settings;

        public AccountingController(AccountingService accounting, AppDbContext context, AuditService audit,
            SystemSettingService settings)
        {
            _accounting = accounting;
            _context = context;
            _audit = audit;
            _settings = settings;
        }

        private string UserName => User.Identity?.Name ?? "unknown";

        /// <summary>دليل الحسابات الموحّد مع الأرصدة الجارية</summary>
        [HttpGet("accounts")]
        public async Task<IActionResult> GetAccounts()
        {
            var accounts = await _context.Accounts
                .OrderBy(a => a.Code)
                .Select(a => new
                {
                    a.Id,
                    a.Code,
                    a.Name,
                    a.Type,
                    a.CurrentBalance,
                    a.OpeningBalance,
                    a.IsActive,
                    a.IsPostable
                })
                .ToListAsync();
            return Ok(ApiResponse<object>.Ok(accounts));
        }

        /// <summary>ترحيل قيد يدوي متوازن (غير قابل للتعديل بعد الترحيل)</summary>
        [HttpPost("journal-entries")]
        public async Task<IActionResult> PostJournalEntry([FromBody] PostJournalEntryRequest request)
        {
            if (request.Debits == null || request.Credits == null)
                return BadRequest(ApiResponse<string>.Fail("الجوانب المدينة والدائنة مطلوبة"));

            var reference = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim();
            // العمود VARCHAR(40): المرجع الأطول كان يُبتر بصمت أو يفجر الحفظ.
            if (reference != null && reference.Length > 40)
                return BadRequest(ApiResponse<string>.Fail("مرجع القيد يجب ألا يتجاوز 40 خانة"));

            try
            {
                var entry = await _accounting.PostJournalEntryAsync(
                    request.Description ?? "قيد يدوي",
                    request.Debits,
                    request.Credits,
                    request.Date,
                    UserName,
                    reference);

                await _audit.Log("Create", "JournalEntry", entry.Id);
                return Ok(ApiResponse<object>.Ok(new
                {
                    entry.Id,
                    entry.ReferenceNumber,
                    entry.Date,
                    entry.Description,
                    entry.CreatedBy,
                    lines = entry.Lines.Select(l => new { l.AccountId, l.Debit, l.Credit })
                }, $"تم ترحيل القيد {entry.ReferenceNumber}"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>دفتر اليومية (آخر القيود)</summary>
        [HttpGet("journal-entries")]
        public async Task<IActionResult> GetJournalEntries([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int take = 100)
        {
            if (take < 1) take = 1;
            if (take > 500) take = 500;

            var query = _context.JournalEntries
                .Include(e => e.Lines)
                .ThenInclude(l => l.Account)
                .AsNoTracking()
                .AsQueryable();

            if (from.HasValue) query = query.Where(e => e.Date >= BusinessDates.Local(from.Value).Date);
            if (to.HasValue) query = query.Where(e => e.Date < BusinessDates.Local(to.Value).Date.AddDays(1));

            var entries = await query
                .OrderByDescending(e => e.Date)
                .ThenByDescending(e => e.Id)
                .Take(take)
                .Select(e => new
                {
                    e.Id,
                    e.ReferenceNumber,
                    e.Date,
                    e.Description,
                    e.CreatedBy,
                    lines = e.Lines.Select(l => new
                    {
                        accountCode = l.Account.Code,
                        accountName = l.Account.Name,
                        l.Debit,
                        l.Credit
                    })
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(entries));
        }

        [HttpGet("trial-balance")]
        public async Task<IActionResult> TrialBalance([FromQuery] DateTime? from, [FromQuery] DateTime? to)
            => Ok(ApiResponse<object>.Ok(await _accounting.GetTrialBalanceAsync(BusinessDates.Local(from), BusinessDates.Local(to))));

        [HttpGet("income-statement")]
        public async Task<IActionResult> IncomeStatement([FromQuery] DateTime? from, [FromQuery] DateTime? to)
            => Ok(ApiResponse<object>.Ok(await _accounting.GetIncomeStatementAsync(BusinessDates.Local(from), BusinessDates.Local(to))));

        [HttpGet("balance-sheet")]
        public async Task<IActionResult> BalanceSheet([FromQuery] DateTime? asOf)
            => Ok(ApiResponse<object>.Ok(await _accounting.GetBalanceSheetAsync(BusinessDates.Local(asOf))));

        /// <summary>إعادة احتساب أرصدة كل الحسابات من القيود الفعلية</summary>
        [HttpPost("recalculate-balances")]
        public async Task<IActionResult> RecalculateBalances()
        {
            await _accounting.RecalculateAccountBalancesAsync();
            await _audit.Log("Recalculate", "AccountBalances", 0);
            return Ok(ApiResponse<object>.Ok(null, "تمت إعادة احتساب الأرصدة من القيود"));
        }

        /// <summary>
        /// ترحيل ما لم يُرحَّل من الأرصدة الافتتاحية (OPEN-…). الطلب idempotent:
        /// ما دام الدفتر يطابق الرصيد المدوَّن لا يُضاف قيد، والتعديل يُتمّ الفرق.
        /// </summary>
        [HttpPost("opening-balances")]
        public async Task<IActionResult> PostOpeningBalances([FromQuery] int? accountId)
        {
            try
            {
                var postings = await _accounting.PostOpeningBalancesAsync(UserName, accountId);
                foreach (var p in postings)
                    await _audit.Log("PostOpening", "Account", 0, $"{p.Reference} | {p.Code} | {p.Side} {p.Amount:N2}");

                return Ok(ApiResponse<object>.Ok(postings, postings.Count == 0
                    ? "لا أرصدة افتتاحية ناقصة — الدفتر مطابق"
                    : $"رُحِّلت {postings.Count} قيد رصيد افتتاحي"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// المراجع المكرّرة في JournalEntries: ما دامت موجودة يرفض MySQL بناء الفهرس
        /// الفريد، فترحيل القيد مرتين يبقى ممكناً. هذه القائمة هي عمل التسوية.
        /// </summary>
        [HttpGet("duplicate-references")]
        public async Task<IActionResult> DuplicateReferences()
        {
            // قائمة المعرّفات لا تُطلب داخل الـ GroupBy: Pomelo لا يترجم Take على
            // مجموعة متجمّعة، فتسقط الاستعلام كلها بدل أن تُرجع نصفاً.
            var groups = await _context.JournalEntries
                .Where(e => e.ReferenceNumber != null)
                .GroupBy(e => e.ReferenceNumber)
                .Select(g => new { ReferenceNumber = g.Key, Count = g.Count() })
                .Where(r => r.Count > 1)
                .OrderByDescending(r => r.Count)
                .Take(200)
                .ToListAsync();

            var refs = groups.Select(g => g.ReferenceNumber).ToList();
            var rows = await _context.JournalEntries
                .Where(e => refs.Contains(e.ReferenceNumber))
                .OrderBy(e => e.ReferenceNumber).ThenBy(e => e.Id)
                .Select(e => new { e.Id, e.ReferenceNumber, e.Date, e.Description })
                .ToListAsync();

            var byRef = rows.GroupBy(r => r.ReferenceNumber)
                .ToDictionary(g => g.Key, g => g.ToList());

            return Ok(ApiResponse<object>.Ok(new
            {
                count = groups.Count,
                entries = groups.Select(g => new
                {
                    g.ReferenceNumber,
                    g.Count,
                    ids = byRef[g.ReferenceNumber].Select(r => r.Id).ToList(),
                    descriptions = byRef[g.ReferenceNumber].Select(r => r.Description).Take(3).ToList()
                })
            }, groups.Count == 0
                ? "لا مراجع مكرّرة — الفهرس الفريد قابل للبناء"
                : $"{groups.Count} مرجع مكرر — يُبنى الفهرس الفريد بعد تسويتها"));
        }

        /// <summary>تشغيل الإهلاك الدوري لكل الأصول غير المهلكة</summary>
        [HttpPost("depreciation/run")]
        public async Task<IActionResult> RunDepreciation([FromQuery] DateTime? asOf)
        {
            var result = await _accounting.PostPeriodicDepreciationAsync(BusinessDates.Local(asOf), UserName);
            await _audit.Log("Run", "Depreciation", 0);
            return Ok(ApiResponse<object>.Ok(result, "تم تنفيذ الإهلاك الدوري"));
        }

        // ==================== الأصول الثابتة ====================

        [HttpGet("fixed-assets")]
        public async Task<IActionResult> GetFixedAssets()
        {
            var assets = await _context.FixedAssets.OrderBy(a => a.Name).ToListAsync();
            return Ok(ApiResponse<object>.Ok(assets));
        }

        /// <summary>تسجيل أصل ثابت مع قيد الشراء: مدين 1301 | دائن صندوق الدفع</summary>
        [HttpPost("fixed-assets")]
        public async Task<IActionResult> CreateFixedAsset([FromBody] CreateFixedAssetRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم الأصل مطلوب"));
            if (request.PurchaseCost <= 0)
                return BadRequest(ApiResponse<string>.Fail("قيمة الأصل يجب أن تكون أكبر من صفر"));

            var payFrom = request.PayFromAccountCode == "1102" ? "1102" : "1101";

            var asset = new FixedAsset
            {
                Name = request.Name,
                PurchaseCost = request.PurchaseCost,
                PurchaseDate = request.PurchaseDate ?? DateTime.Now,
                CurrentBookValue = request.PurchaseCost,
                DepreciationRate = request.DepreciationRate
            };
            _context.FixedAssets.Add(asset);
            await _context.SaveChangesAsync();

            try
            {
                await _accounting.PostJournalEntryAsync(
                    $"شراء أصل ثابت: {asset.Name}",
                    new Dictionary<string, decimal> { { "1301", asset.PurchaseCost } },
                    new Dictionary<string, decimal> { { payFrom, asset.PurchaseCost } },
                    asset.PurchaseDate,
                    UserName);
            }
            catch (Exception ex)
            {
                _context.FixedAssets.Remove(asset);
                await _context.SaveChangesAsync();
                return BadRequest(ApiResponse<string>.Fail($"لم يُسجَّل الأصل لأن قيده فشل: {ex.Message}"));
            }

            await _audit.Log("Create", "FixedAsset", asset.Id);
            return Ok(ApiResponse<object>.Ok(asset, "تم تسجيل الأصل وترحيل قيد شرائه"));
        }

        // ==================== الموردون ====================

        [HttpGet("suppliers")]
        public async Task<IActionResult> GetSuppliers()
        {
            var suppliers = await _context.Suppliers.OrderBy(s => s.Name).ToListAsync();
            return Ok(ApiResponse<object>.Ok(suppliers));
        }

        [HttpPost("suppliers")]
        public async Task<IActionResult> CreateSupplier([FromBody] Supplier supplier)
        {
            if (string.IsNullOrWhiteSpace(supplier.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم المورد مطلوب"));
            supplier.Balance = 0;
            _context.Suppliers.Add(supplier);
            await _context.SaveChangesAsync();
            await _audit.Log("Create", "Supplier", supplier.Id);
            return Ok(ApiResponse<object>.Ok(supplier, "تم إضافة المورد"));
        }

        // ==================== صندوق الدولار (طبقة العملة الأجنبية) ====================

        /// <summary>حركة دولار على صندوق العملة الأجنبية مع قيدها بالليرة على الدفتر</summary>
        [HttpPost("cash-box-entries")]
        public async Task<IActionResult> PostCashBoxEntry([FromBody] PostCashBoxEntryRequest request)
        {
            var boxCode = string.IsNullOrWhiteSpace(request.AccountCode) ? "1103" : request.AccountCode;
            if (request.ForeignAmount <= 0)
                return BadRequest(ApiResponse<string>.Fail("المبلغ الأجنبي يجب أن يكون أكبر من صفر"));
            if (string.IsNullOrWhiteSpace(request.CounterAccountCode))
                return BadRequest(ApiResponse<string>.Fail("الحساب المقابل مطلوب (مثلاً 4101 إيراد أو 1201 مخزون)"));

            var cur = NormalizeCurrency(request.Currency);
            var rate = request.ExchangeRate;
            if (rate <= 0)
            {
                // بلا سعر مُرسل لا يعني بسعر 1:1: كان الدولار يُقيَّم دولاره ليرة،
                // فيدخل الصندوق مالٌ ويخرج منه قيدٌ بأقل من قيمته بعشرات المرات.
                var now = DateTime.Now;
                rate = await _context.ExchangeRates
                    .Where(r => r.Currency == cur && r.EffectiveDate <= now)
                    .OrderByDescending(r => r.EffectiveDate)
                    .Select(r => r.Rate)
                    .FirstOrDefaultAsync();
                if (rate <= 0)
                    return BadRequest(ApiResponse<string>.Fail(
                        $"لا سعر صرف مسجَّل لـ {cur} — أرسل ExchangeRate أو سجّل سعراً من /api/accounting/exchange-rates"));
            }

            var syp = InvoiceCurrency.Round(request.ForeignAmount * rate);
            var direction = request.Direction == "Out" ? "Out" : "In";

            var entry = new CashBoxEntry
            {
                AccountCode = boxCode,
                Currency = cur,
                ForeignAmount = request.ForeignAmount,
                ExchangeRate = rate,
                SypAmount = syp,
                Direction = direction,
                Source = string.IsNullOrWhiteSpace(request.Source) ? "Manual" : request.Source,
                Reference = request.Reference,
                Notes = request.Notes,
                CreatedAt = DateTime.Now
            };
            _context.CashBoxEntries.Add(entry);

            try
            {
                if (direction == "In")
                {
                    await _accounting.PostJournalEntryAsync(
                        $"دخول عملة أجنبية {entry.ForeignAmount:N2} {entry.Currency} @ {rate:N0} — {entry.Source}",
                        new Dictionary<string, decimal> { { boxCode, syp } },
                        new Dictionary<string, decimal> { { request.CounterAccountCode, syp } },
                        null,
                        UserName);
                }
                else
                {
                    await _accounting.PostJournalEntryAsync(
                        $"خروج عملة أجنبية {entry.ForeignAmount:N2} {entry.Currency} @ {rate:N0} — {entry.Source}",
                        new Dictionary<string, decimal> { { request.CounterAccountCode, syp } },
                        new Dictionary<string, decimal> { { boxCode, syp } },
                        null,
                        UserName);
                }
            }
            catch (Exception ex)
            {
                _context.CashBoxEntries.Remove(entry);
                await _context.SaveChangesAsync();
                return BadRequest(ApiResponse<string>.Fail($"لم تُسجَّل الحركة لأن قيدها فشل: {ex.Message}"));
            }

            await _audit.Log("Create", "CashBoxEntry", entry.Id);
            return Ok(ApiResponse<object>.Ok(entry, "تم تسجيل حركة الصندوق وترحيل قيدها"));
        }

        [HttpGet("cash-box-entries")]
        public async Task<IActionResult> GetCashBoxEntries([FromQuery] string accountCode = "1103", [FromQuery] int take = 200)
        {
            if (take < 1) take = 1;
            if (take > 500) take = 500;
            var entries = await _context.CashBoxEntries
                .Where(e => e.AccountCode == accountCode)
                .OrderByDescending(e => e.CreatedAt)
                .Take(take)
                .ToListAsync();
            return Ok(ApiResponse<object>.Ok(entries));
        }

        // ==================== أسعار الصرف ====================

        /// <summary>
        /// السعر الجاري: أحدث سعر مُفعّله وصل. سعرٌ بتاريخ مستقبلي لا يُرجَّح لأنه لم
        /// يحلّ بعد، وبلا سجلّ يعود صفرًا مع «isDefault» ليقرأه الموقع تحذيراً لا رقمًا.
        /// </summary>
        [HttpGet("exchange-rates/latest")]
        public async Task<IActionResult> LatestExchangeRate([FromQuery] string currency = "USD")
        {
            var cur = NormalizeCurrency(currency);
            var now = DateTime.Now;
            var row = await _context.ExchangeRates
                .Where(r => r.Currency == cur && r.EffectiveDate <= now)
                .OrderByDescending(r => r.EffectiveDate)
                .FirstOrDefaultAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                currency = cur,
                rate = row?.Rate ?? 0,
                effectiveDate = row?.EffectiveDate,
                source = row?.Source,
                isDefault = row == null
            }, row == null ? $"لا سعر مسجَّل لـ {cur}" : $"سعر {cur} = {row.Rate:N0} ل.س"));
        }

        [HttpGet("exchange-rates")]
        public async Task<IActionResult> GetExchangeRates([FromQuery] string currency = null, [FromQuery] int take = 100)
        {
            if (take < 1) take = 1;
            if (take > 500) take = 500;
            var q = _context.ExchangeRates.AsQueryable();
            if (!string.IsNullOrWhiteSpace(currency))
            {
                var cur = NormalizeCurrency(currency);
                q = q.Where(r => r.Currency == cur);
            }
            var rows = await q.OrderByDescending(r => r.EffectiveDate).ThenByDescending(r => r.Id).Take(take).ToListAsync();

            // آخر سعر وصل لكل عملة، لا لكل صف: الشاشة تعرض «USD الآن» لا سطراً مكرراً.
            var current = rows
                .Where(r => r.EffectiveDate <= DateTime.Now)
                .GroupBy(r => r.Currency)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.EffectiveDate).First().Rate);

            return Ok(ApiResponse<object>.Ok(new { rows, current }));
        }

        /// <summary>تسجيل سعر اليوم لعملة؛ إعادة التسجيل في اليوم نفسه تعديلٌ لا صفٌّ ثانٍ.</summary>
        [HttpPost("exchange-rates")]
        public async Task<IActionResult> PostExchangeRate([FromBody] PostExchangeRateRequest request)
        {
            if (request == null)
                return BadRequest(ApiResponse<string>.Fail("الطلب فارغ"));

            // المفتاحُ المُعلَنُ لا يُقابَلُ بصمتٍ: مَن أشعلَهُ طلبَ رفّاً يتغيَّرُ، ولا رفَّ
            // يتغيَّرُ في هذا التصميمِ — فيُرفَضُ التسجيلُ برسالةٍ لا تُذرُ شكّاً في رقمٍ.
            if (await _settings.GetBoolAsync(GoodsShelf.RateRepricingSwitchKey, false))
                return BadRequest(ApiResponse<string>.Fail(GoodsShelf.RateRepricingRefusal));

            var cur = NormalizeCurrency(request.Currency);
            if (request.Rate <= 0)
                return BadRequest(ApiResponse<string>.Fail("السعر يجب أن يكون أكبر من صفر"));

            var day = (request.EffectiveDate ?? DateTime.Now).Date;
            if (day > DateTime.Now.Date)
                return BadRequest(ApiResponse<string>.Fail("لا يُسجَّل سعر لمستقبل قادم"));

            var row = await _context.ExchangeRates
                .FirstOrDefaultAsync(r => r.Currency == cur && r.EffectiveDate >= day && r.EffectiveDate < day.AddDays(1));

            bool updated = row != null;
            if (updated)
            {
                row.Rate = request.Rate;
                row.Source = string.IsNullOrWhiteSpace(request.Source) ? row.Source : request.Source.Trim();
                if (!string.IsNullOrWhiteSpace(request.Notes)) row.Notes = request.Notes.Trim();
            }
            else
            {
                row = new ExchangeRate
                {
                    Currency = cur,
                    Rate = request.Rate,
                    EffectiveDate = (request.EffectiveDate ?? DateTime.Now).Date
                        .AddHours(12), // منتصف اليوم: المُدخل بتاريخ فقط يسبق لاحقَ اليوم ويلحق سابقه
                    Source = string.IsNullOrWhiteSpace(request.Source) ? "Manual" : request.Source.Trim(),
                    Notes = request.Notes?.Trim(),
                    CreatedBy = UserName,
                    CreatedAt = DateTime.Now
                };
                _context.ExchangeRates.Add(row);
            }

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // الفهرس الفريد هو الحاجز: ضغطتان على زر الحفظ كانتا ستُنتجان
                // سعرين لنفس اليوم فيتغيّر «آخر سعر» بحسب من وصل أخيراً.
                _context.Entry(row).State = EntityState.Detached;
                return BadRequest(ApiResponse<string>.Fail($"سعر {cur} لهذا اليوم مسجَّل — عدّله من القائمة"));
            }

            await _audit.Log(updated ? "Update" : "Create", "ExchangeRate", row.Id);
            return Ok(ApiResponse<object>.Ok(row,
                updated ? $"تم تحديث سعر {cur} إلى {row.Rate:N0} ل.س" : $"تم تسجيل سعر {cur} = {row.Rate:N0} ل.س"));
        }

        [HttpDelete("exchange-rates/{id}")]
        public async Task<IActionResult> DeleteExchangeRate(int id)
        {
            var row = await _context.ExchangeRates.FindAsync(id);
            if (row == null) return NotFound(ApiResponse<string>.Fail("السعر غير موجود"));

            // الحركات تحتفظ بسعرها في صفّها، فحذف السجل لا يعيد تقييم ما رُحّل.
            _context.ExchangeRates.Remove(row);
            await _context.SaveChangesAsync();
            await _audit.Log("Delete", "ExchangeRate", id);
            return Ok(ApiResponse<string>.Ok("تم حذف السعر — الحركات المسجّلة به تبقى كما رحّلت"));
        }

        private static string NormalizeCurrency(string currency) =>
            string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant();
    }

    public class PostJournalEntryRequest
    {
        public string Description { get; set; }
        public Dictionary<string, decimal> Debits { get; set; }
        public Dictionary<string, decimal> Credits { get; set; }
        public DateTime? Date { get; set; }

        /// <summary>
        /// مرجع اختياري يربط القيد بوثيقته الورقية. الفهرس الفريد يرفض التكرار،
        /// فمن يرسل مرجع فاتورة مرتين يحصل على قيد واحد لا قيدان.
        /// </summary>
        public string ReferenceNumber { get; set; }
    }

    public class CreateFixedAssetRequest
    {
        public string Name { get; set; }
        public decimal PurchaseCost { get; set; }
        public DateTime? PurchaseDate { get; set; }

        /// <summary>نسبة الإهلاك السنوية (20 = 20%)</summary>
        public decimal DepreciationRate { get; set; }

        /// <summary>صندوق الدفع: 1101 نقدية (افتراضي) أو 1102 بنك</summary>
        public string PayFromAccountCode { get; set; }
    }

    public class PostCashBoxEntryRequest
    {
        /// <summary>افتراضي 1103 صندوق الدولار</summary>
        public string AccountCode { get; set; }

        /// <summary>عملة الحركة؛ بلا إرسال تُقرأ USD</summary>
        public string Currency { get; set; }

        /// <summary>In / Out</summary>
        public string Direction { get; set; } = "In";

        public decimal ForeignAmount { get; set; }

        /// <summary>
        /// سعر الليرة للوحدة. صفر أو أقل يعني «استخدم آخر سعر مسجَّل»، فالحركة لا تُقيَّم
        /// 1:1 على أنها دولار بدولار حين ينسى المُدخِل السعر.
        /// </summary>
        public decimal ExchangeRate { get; set; }

        /// <summary>الحساب المقابل بالليرة: 4101 مبيعات، 1201 مخزون، 2101 موردون...</summary>
        public string CounterAccountCode { get; set; }

        public string Source { get; set; }
        public string Reference { get; set; }
        public string Notes { get; set; }
    }

    public class PostExchangeRateRequest
    {
        public string Currency { get; set; }

        /// <summary>كم تبلغ الليرة وحدةُ العملة</summary>
        public decimal Rate { get; set; }

        /// <summary>تاريخ السريان؛ بلا إرسال = اليوم</summary>
        public DateTime? EffectiveDate { get; set; }

        public string Source { get; set; }
        public string Notes { get; set; }
    }
}
