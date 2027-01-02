using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Collections.Generic;
using ISPSystem.Services;
using System.Globalization;

namespace ISPSystem.backend.Controllers
{
    [ApiController]
    [Route("api/financial")]
    [Authorize(Policy = "Staff")]
    // بوابةٌ واحدةٌ للصنفِ كلِّهِ هي بوابةُ الصفحةِ في القائمةِ: من لا يفتحُ «المالية»
    // لا يقرأُ ملخّصَها ولا تقريرَها ولا إحصاءَ مصروفاتِها بالمعرّفِ المباشر.
    [HasPermission("reports.view", "reports.financial")]
    public class FinancialController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ExpenseService _expenses;
        private readonly BranchScopeService _branches;
        private readonly ActorScopeService _actors;
        private readonly GoodsMarginService _margin;

        public FinancialController(AppDbContext context, ExpenseService expenses, BranchScopeService branches,
            ActorScopeService actors, GoodsMarginService margin)
        {
            _context = context;
            _expenses = expenses;
            _branches = branches;
            _actors = actors;
            _margin = margin;
        }

        // من أدخل السند؟ بلا هذا يُسجَّل المصروف مجهول المُدخِل
        private int? UserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        // 📊 لوحة التحكم المالية المجمعة (تحسين فائق للأداء)
        [HttpGet("dashboard")]
        public async Task<IActionResult> GetFinancialDashboard()
        {
            // اللوحة تُلخّص ما تُظهره القوائم، لا ما تملكه الشركة: مجموعٌ يلمّ تحصيلَ
            // مركزٍ آخر يُقرأ ربحاً لمركز صاحبه. كل استعلامٍ هنا يُرشَّح كما تُرشَّح
            // قائمتُه، فتتطابق الأرقام مع الجدول الذي تحتها.
            var scope = await _branches.CurrentAsync();

            var now = DateTime.Now;
            var today = now.Date;
            var tomorrow = today.AddDays(1);
            var startOfMonth = new DateTime(today.Year, now.Month, 1);
            var startOfYear = new DateTime(today.Year, 1, 1);
            var startOfNextYear = startOfYear.AddYears(1);

            // بداية الأسبوع = أحد هذا الأسبوع، لا غدُه. كان الحساب
            // today.AddDays(-DayOfWeek + 1) يعطي الاثنين التالي حين يكون اليوم هو
            // الأحد، فتُغلَق النافذة ويُكتب «إيراد الأسبوع 0» طوال يوم الأحد
            // (قياساً على قاعدة تجربة: أحدٌ و todayRevenue=75649 مقابل weekRevenue=0).
            // والمقارنة على العمود مباشرة بلا .Date لتعمل الفهارس.
            var startOfWeek = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));

            // 1. مجاميعُ الإيراداتِ: جولةٌ واحدةٌ على القاعدةِ بدلَ ستٍّ.
            // والرقمُ يُبنى من دفترِ الدفعاتِ الذي تراهُ هذه اليدُ لا من الجدولِ كلِّه:
            // من حُجِبَ عنهُ سطرُ زميلِهِ في القائمةِ لا يقرَأُ مجموعَهُ في البطاقةِ
            // العليا، وإلا كانَ المجموعُ تسريباً بأثرٍ رجعيٍّ لما أغلقتهُ السلسلةُ،
            // وكانَ «إيرادُ الشهرِ» عدّاً لا يطابقُ أسطُرَ الكشفِ تحتَهُ.
            var payRows = await _actors.NarrowByActorAsync(
                _branches.FilterByClient(_context.Payments.AsNoTracking(), scope, p => p.ClientId),
                scope, ActorScopeService.PaymentsAll, p => p.CreatedByUserId);

            var pay = await payRows
                .GroupBy(p => 1)
                .Select(g => new
                {
                    Count = g.Count(),
                    Total = g.Sum(p => p.Status == "Completed" ? p.Amount : 0m),
                    Today = g.Sum(p => p.Status == "Completed" && p.Date >= today && p.Date < tomorrow ? p.Amount : 0m),
                    Week = g.Sum(p => p.Status == "Completed" && p.Date >= startOfWeek ? p.Amount : 0m),
                    Month = g.Sum(p => p.Status == "Completed" && p.Date >= startOfMonth ? p.Amount : 0m),
                    Year = g.Sum(p => p.Status == "Completed" && p.Date >= startOfYear ? p.Amount : 0m)
                })
                .FirstOrDefaultAsync();

            var totalPaymentsCount = pay?.Count ?? 0;
            var todayRevenue = pay?.Today ?? 0m;
            var weekRevenue = pay?.Week ?? 0m;
            var monthRevenue = pay?.Month ?? 0m;
            var yearRevenue = pay?.Year ?? 0m;
            var totalRevenue = pay?.Total ?? 0m;

            // 2. مجاميع المصروفات في جولة واحدة
            // التجميعُ على القيمة الليريةِ لا على الرقم: سندٌ بصندوقٍ دولاريٍّ يحمل
            // «50» دولاراً، وجمعُها مع مصروفاتٍ ليريّة يجعل منها مئةً لا تساوي شيئاً.
            // الصفوفُ القديمةُ بلا BaseAmount كانت ليرةً فعلاً، فالفراغُ يقرؤها ليرة.
            var exp = await _branches
                .Filter(_context.Expenses.AsNoTracking(), scope, e => e.BranchId)
                .GroupBy(e => 1)
                .Select(g => new
                {
                    Total = g.Sum(e => e.BaseAmount ?? e.Amount),
                    Today = g.Sum(e => e.Date >= today && e.Date < tomorrow ? (e.BaseAmount ?? e.Amount) : 0m),
                    Month = g.Sum(e => e.Date >= startOfMonth ? (e.BaseAmount ?? e.Amount) : 0m)
                })
                .FirstOrDefaultAsync();

            var todayExpenses = exp?.Today ?? 0m;
            var monthExpenses = exp?.Month ?? 0m;
            var totalExpenses = exp?.Total ?? 0m;

            // 3. الفواتير: تُعدّ في القاعدة. كانت كل صفوف الجدول تُحمَّل إلى الذاكرة
            // لِيُحسب منها العدد والمبلغ، فتكبر مع كل فاتورة آليّة شهرياً.
            // والعددُ من دفترِ الفواتيرِ الذي تُطابقُهُ القائمةُ لا من الجدولِ كلِّه،
            // كما في «تقريرِ_كشفِ_الحساباتِ» فوقَ — سطرٌ محجوبٌ في /api/invoices لا
            // يبقَى عدّاً ومبلغاً في بطاقةٍ عليا، وإلا كانَ البابُ رقمُ السطرِ لا اليدُ.
            var invRows = await _actors.NarrowByActorAsync(
                _branches.FilterByClient(_context.Invoices.AsNoTracking(), scope, i => i.ClientId),
                scope, ActorScopeService.InvoicesAll, i => i.CreatedByUserId);

            var inv = await invRows
                .GroupBy(i => 1)
                .Select(g => new
                {
                    Count = g.Count(),
                    Paid = g.Sum(i => i.IsPaid ? 1 : 0),
                    Overdue = g.Sum(i => !i.IsPaid && i.DueDate < now ? 1 : 0),
                    OverdueAmount = g.Sum(i => !i.IsPaid && i.DueDate < now ? i.Total : 0m)
                })
                .FirstOrDefaultAsync();

            var totalInvoices = inv?.Count ?? 0;
            var paidInvoices = inv?.Paid ?? 0;
            var unpaidInvoices = totalInvoices - paidInvoices;
            var overdueInvoices = inv?.Overdue ?? 0;
            var overdueAmount = inv?.OverdueAmount ?? 0m;

            // 4. الرسمُ البيانيُّ الشهريُّ: التجميعُ في القاعدةِ بشهرَيِ السنةِ لا بكلِّ
            // الصفوفِ، ومِنَ الدفعاتِ المرئيّةِ وحدها — من حُجِبَت عنهُ دفعةٌ في البطاقةِ
            // العليا لا يقرَأُ ظلَّها في عمودِ الشهرِ، وإلا كانَ المخطَّطُ ينطقُ بما
            // كتمَهُ الدفترُ.
            var revenueByMonth = await (await _actors.NarrowByActorAsync(
                _branches.FilterByClient(_context.Payments.AsNoTracking()
                    .Where(p => p.Status == "Completed" && p.Date >= startOfYear && p.Date < startOfNextYear),
                    scope, p => p.ClientId),
                scope, ActorScopeService.PaymentsAll, p => p.CreatedByUserId))
                .GroupBy(p => p.Date.Month)
                .Select(g => new { Month = g.Key, Amount = g.Sum(p => p.Amount) })
                .ToListAsync();

            // المصروفاتُ تُجمَعُ من مركزِهِ لا من يدِهِ، والسببُ ليس غيابَ العمودِ:
            // «Expense.CreatedBy» موجودٌ ويوقّعُهُ مسارُ التسجيلِ، لكن لا رمزَ
            // «expenses.view.all» في الكتالوجِ يوسّعُ الدفترَ، فحصرُها بيدٍ بلا واسطةٍ
            // يعني سطراً مخفيّاً لا يملِكُ المالكُ إظهارَهُ ولا يُترجَمُ إلى قرارِ منحٍ.
            // القرارُ مكتوبٌ لا سهوٌ: البابُ محروسٌ برمزِ البوابةِ («reports.financial»)
            // لا بيدِ المُدخِلِ، والعمودُ باقٍ للشاشةِ تسمّيهُ من دونِ أن يحكمَ بهِ.
            var expenseByMonth = await _branches
                .Filter(_context.Expenses.AsNoTracking()
                    .Where(e => e.Date >= startOfYear && e.Date < startOfNextYear),
                    scope, e => e.BranchId)
                .GroupBy(e => e.Date.Month)
                .Select(g => new { Month = g.Key, Amount = g.Sum(e => e.BaseAmount ?? e.Amount) })
                .ToListAsync();

            var monthlyData = new List<MonthlyRevenueDto>();

            for (int i = 1; i <= 12; i++)
            {
                var revenue = revenueByMonth.Where(m => m.Month == i).Sum(m => m.Amount);
                var expenses = expenseByMonth.Where(m => m.Month == i).Sum(m => m.Amount);

                monthlyData.Add(new MonthlyRevenueDto
                {
                    // الصورة الرسمية تحمل DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true،
                    // ففيها CurrentCulture محايد وكان يعيد أسماء الأشهر بالإنكليزية
                    // في تقرير عربي (على Windows يظهر التقويم العربي فيُخفى العيب).
                    Month = HrService.MonthNameAr(i),
                    Revenue = revenue,
                    Expenses = expenses,
                    // العمودُ فائضٌ نقديٌّ لا ربحٌ: تكلفةُ ما خرجَ من الرفوفِ لا تُعرَفُ
                    // من هذينِ الرقمينِ، ومن سمّاهُ ربحاً أقرأَ المخطَّطَ مالاً ناقصاً
                    // بضاعةً ولم يسمِّ النقصَ.
                    Surplus = revenue - expenses
                });
            }

            // 5. المصروفات الموزعة حسب الفئة — النِّسَب على مجموعِه هو لا على مجموع الشركة،
            // وإلا قرأ «إيجار ٤٠٪» من دفترٍ لا يتضمن الإيجار.
            var expensesByCategory = await _branches
                .Filter(_context.Expenses.AsNoTracking(), scope, e => e.BranchId)
                .GroupBy(e => e.Category)
                .Select(g => new CategoryExpenseDto
                {
                    Category = g.Key,
                    Amount = g.Sum(e => e.BaseAmount ?? e.Amount),
                    Percentage = totalExpenses > 0
                        ? (int)((g.Sum(e => e.BaseAmount ?? e.Amount) / totalExpenses) * 100) : 0
                })
                .ToListAsync();

            // هامشُ البضاعةِ يُسألُ في نفسِ النطاقِ: رقمٌ في بطاقةٍ عليا لا يطابقُ
            // الأسطُرَ تحتَها هوَ الرقمُ الذي يخطوُ على الميزانِ أوَّلَ ما يخطوُ عليهِ.
            // والفرجُ بينَ «مؤكَّدٍ» و«معلَّقٍ» لا يملِكُهُ هذا البابُ وحدَهُ، فلهُ
            // تقريرُهُ الكاملُ على «/api/reports/goods-margin» — وما هنا بطاقةٌ تسمّي.
            var margin = await _margin.SummarizeAsync(startOfMonth, now, scope);

            var result = new FinancialDashboardDto
            {
                TodayRevenue = todayRevenue,
                WeekRevenue = weekRevenue,
                MonthRevenue = monthRevenue,
                YearRevenue = yearRevenue,
                TotalRevenue = totalRevenue,
                TodayExpenses = todayExpenses,
                MonthExpenses = monthExpenses,
                TotalExpenses = totalExpenses,
                // الاسمُ يسمّي مصدرَ الرقمِ: تحصيلٌ في دفترِ الدفعاتِ ناقصَ مصروفاتٍ
                // مسجَّلةٍ — لا ربحُ بضاعةٍ ولا ربحُ اشتراكٍ. ومَن قرَأَ «ربحاً» هنا
                // حسَبَ ثمنَ ما خرجَ من الرفِّ صفراً لم يقلْهُ أحدٌ.
                TodaySurplus = todayRevenue - todayExpenses,
                MonthSurplus = monthRevenue - monthExpenses,
                TotalSurplus = totalRevenue - totalExpenses,
                MonthMarginConfirmedSyp = margin.MarginConfirmedSyp,
                MonthMarginPendingSyp = margin.MarginPendingSyp,
                MonthMarginUnpricedLines = margin.MarginUnknownLines,
                GoodsMarginIsFinal = margin.IsFinal,
                TotalInvoices = totalInvoices,
                PaidInvoices = paidInvoices,
                UnpaidInvoices = unpaidInvoices,
                OverdueInvoices = overdueInvoices,
                OverdueAmount = overdueAmount,
                TotalPayments = totalPaymentsCount,
                AveragePayment = totalRevenue > 0 && totalPaymentsCount > 0 ? totalRevenue / totalPaymentsCount : 0,
                MonthlyRevenue = monthlyData,
                ExpensesByCategory = expensesByCategory
            };

            return Ok(ApiResponse<FinancialDashboardDto>.Ok(result));
        }

        // 📅 توليد كشف الحسابات والتقرير المالي التفصيلي بفترة زمنية محددة
        [HttpGet("report")]
        public async Task<IActionResult> GetFinancialReport(DateTime? startDate, DateTime? endDate)
        {
            var start = BusinessDates.From(startDate, DateTime.Now.AddMonths(-1));
            var end = BusinessDates.Until(endDate, DateTime.Now);
            var scope = await _branches.CurrentAsync();

            // كشفٌ يُطبع ويُوقَّع: سطرٌ من مركزٍ آخر فيه مبلغٌ وعميلٌ ليس لصاحب الشاشة.
            // صفوف الكشف تُختصر في القاعدة على الخانات المطبوعة: كانت الكيانات
            // كاملة مع عميل كل صفّ تُحمَّل وتُتبَّع، فيدفع التقرير مثلي ما يحتاج
            // ويثقل على الخادم في كل مرة يُفتح فيها كشف شهر.
            // والسطرُ من زميلِهِ في مركزِهِ محجوبٌ أيضاً: هذا هو دفترُ الدفعاتِ الذي
            // تُحجَبُ عنهُ يدٌ بلا «payments.view.all»، فلا يُفتَحُ من بابِ الطباعةِ ما
            // أُغلقَ من بابِ القائمةِ — والمجموعُ يُبنى من الصفوفِ المرئيّةِ لا من جدولٍ
            // ثانٍ، فيبقى الكشفُ صادقاً مع نفسِهِ سطراً وعدّاً.
            var paymentRows = await _actors.NarrowByActorAsync(
                _branches.FilterByClient(_context.Payments.AsNoTracking()
                    .Where(p => p.Date >= start && p.Date <= end && p.Status == "Completed"),
                    scope, p => p.ClientId),
                scope, ActorScopeService.PaymentsAll, p => p.CreatedByUserId);

            var payments = await paymentRows
                .OrderByDescending(p => p.Date)
                .Select(p => new
                {
                    p.Id,
                    ClientName = p.Client != null ? p.Client.FullName : "عميل مجهول",
                    p.Amount,
                    p.Date,
                    p.PaymentMethod,
                    p.ReferenceNumber
                })
                .ToListAsync();

            var expenses = await _branches
                .Filter(_context.Expenses.AsNoTracking()
                    .Where(e => e.Date >= start && e.Date <= end),
                    scope, e => e.BranchId)
                .OrderByDescending(e => e.Date)
                .Select(e => new
                {
                    e.Id,
                    e.Reason,
                    e.Amount,
                    e.Currency,
                    e.BaseAmount,
                    Lira = e.BaseAmount ?? e.Amount,
                    e.Category,
                    e.Date
                })
                .ToListAsync();

            var invoiceRows = await _actors.NarrowByActorAsync(
                _branches.FilterByClient(_context.Invoices.AsNoTracking()
                    .Where(i => i.Date >= start && i.Date <= end),
                    scope, i => i.ClientId),
                scope, ActorScopeService.InvoicesAll, i => i.CreatedByUserId);

            var invoices = await invoiceRows
                .OrderByDescending(i => i.Date)
                .Select(i => new
                {
                    i.Id,
                    i.InvoiceNumber,
                    ClientName = i.Client != null ? i.Client.FullName : "عميل مجهول",
                    i.Total,
                    i.Date,
                    i.DueDate,
                    i.IsPaid,
                    i.Status
                })
                .ToListAsync();

            var revenue = payments.Sum(p => p.Amount);
            var expenseTotal = expenses.Sum(e => e.Lira);
            var nowForOverdue = DateTime.Now;

            var report = new
            {
                Period = new { Start = start, End = end },
                Summary = new
                {
                    TotalRevenue = revenue,
                    TotalExpenses = expenseTotal,
                    // الكشفُ المطبوعُ يُوقَّعُ ويُحفَظُ في ملفٍ: الرقمُ فائضٌ نقديٌّ
                    // (تحصيلٌ ناقصَ مصروفاتٍ) لا ربحٌ، وتكلفةُ ما خرجَ من الرفِّ ليست
                    // فيهِ — ومن قرَأَ «ربحاً» في دفترٍ مطبوعٍ بنى عليهِ قراراً لا شاهدَ لهُ.
                    NetSurplus = revenue - expenseTotal,
                    TotalInvoices = invoices.Count,
                    PaidInvoices = invoices.Count(i => i.IsPaid),
                    OverdueInvoices = invoices.Count(i => !i.IsPaid && i.DueDate < nowForOverdue)
                },
                Payments = payments,
                Expenses = expenses,
                Invoices = invoices
            };

            return Ok(ApiResponse<object>.Ok(report));
        }

        // ➕ تسجيل سند صرف/مصروف جديد
        [HttpPost("expense")]
        // كانتِ القائمةُ «Admin,Accountant»: المحاسبُ وحدَهُ يملِكُ «expenses.create»،
        // وحاجزُ الصنفِ (reports.*) لم يتغيّرْ، فاليدانِ بقيتا يدًا واحدَةً لا ثالثةَ لَهما.
        [HasPermission("expenses.create")]
        public async Task<IActionResult> AddExpense([FromBody] CreateExpenseDto dto)
        {
            try
            {
                // من /ExpenseService لا من هنا مباشرة: الصفّ وحده بلا خصم صندوق كان
                // يترك الدفتر والميزان النقدي متباعدين في كل سند تُدخله صفحة المالية.
                var expense = await _expenses.Create(dto, UserId,
                    await HttpContext.MayOverrideCustodyAsync(UserId));
                return Ok(ApiResponse<Expense>.Ok(expense, "تم تسجيل المصروف وخصمه من الصندوق"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        // 🔄 تعديل بيانات سند صرف
        [HttpPut("expense/{id}")]
        [HasPermission("expenses.manage")]
        public async Task<IActionResult> UpdateExpense(int id, [FromBody] CreateExpenseDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("البيانات المرسلة فارغة"));

            try
            {
                var expense = await _expenses.Update(id, dto.Amount, dto.Reason, dto.Category, dto.Notes);
                if (expense == null)
                    return NotFound(ApiResponse<string>.Fail("سند الصرف غير موجود"));

                return Ok(ApiResponse<Expense>.Ok(expense,
                    "تم تعديل السند — ما خُصم من الصندوق لا يتغيّر، ولتصحيح المبلغ احذف السند وأعد إدخاله"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ❌ إلغاء وحذف سند صرف (لا يقرؤه إلا الإدارة: رمزٌ بلا قالب)
        [HttpDelete("expense/{id}")]
        // البابُ أضيقُ من «expenses.manage» الذي يقرَأُهُ المحاسبُ على بابِ المصاريفِ:
        // كانَ نصُّهُ «Admin» وحدَهُ، فاسمٌ لا يُمنحُ لأحدٍ يُبقيهِ على يدها.
        [HasPermission("expenses.voucher.delete")]
        public async Task<IActionResult> DeleteExpense(int id)
        {
            if (!await _expenses.Delete(id))
                return NotFound(ApiResponse<string>.Fail("سند الصرف غير موجود"));

            return Ok(ApiResponse<string>.Ok("تم الحذف", "تم حذف السند — حركة الصندوق لا تُعكس تلقائياً"));
        }

        // 📈 إحصائيات بيانية متقدمة للمصروفات وآخر 30 يوماً
        [HttpGet("expenses/stats")]
        public async Task<IActionResult> GetExpenseStats()
        {
            var scope = await _branches.CurrentAsync();
            var mine = _branches.Filter(_context.Expenses.AsNoTracking(), scope, e => e.BranchId);

            // مجموعُ مجموعةٍ فارغةٍ NULL لا صفر، فالتحويل إلى decimal يُسقط الشاشة 500
            // لأول موظفٍ مركزُه بلا سندات.
            var totalExpenses = await mine
                .GroupBy(e => 1)
                .Select(g => g.Sum(e => e.BaseAmount ?? e.Amount))
                .FirstOrDefaultAsync();

            var byCategory = await mine
                .GroupBy(e => e.Category)
                .Select(g => new
                {
                    Category = g.Key,
                    Amount = g.Sum(e => e.BaseAmount ?? e.Amount),
                    Count = g.Count(),
                    Percentage = totalExpenses > 0 ? (int)((g.Sum(e => e.BaseAmount ?? e.Amount) / totalExpenses) * 100) : 0
                })
                .OrderByDescending(x => x.Amount)
                .ToListAsync();

            var thirtyDaysAgo = DateTime.Now.AddDays(-30);
            var last30Days = await mine
                .Where(e => e.Date >= thirtyDaysAgo)
                .GroupBy(e => e.Date.Date)
                .Select(g => new
                {
                    Date = g.Key,
                    Amount = g.Sum(e => e.BaseAmount ?? e.Amount)
                })
                .OrderBy(x => x.Date)
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                Total = totalExpenses,
                ByCategory = byCategory,
                Last30Days = last30Days
            }));
        }
    }
}