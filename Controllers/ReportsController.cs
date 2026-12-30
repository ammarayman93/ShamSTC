using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Services;
using System;
using System.Globalization;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ISPSystem.backend.Controllers
{
    [ApiController]
    [Route("api/reports")]
    [Authorize(Policy = "Staff")]
    [HasPermission("reports.view")] // 🔐 التقاريرُ الحساسةُ لائحةُ أدوارٍ صارت رمزاً: الإدارةُ والمحاسبُ لا غيرُهما
    public class ReportsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;

        public ReportsController(AppDbContext context, BranchScopeService branches)
        {
            _context = context;
            _branches = branches;
        }

        // 📊 تقرير الاشتراكات وحساب معدلات التجديد
        [HttpGet("subscriptions")]
        public async Task<IActionResult> GetSubscriptionsReport([FromQuery] DateTime? startDate, [FromQuery] DateTime? endDate)
        {
            var start = BusinessDates.From(startDate, DateTime.Now.AddMonths(-1));
            var end = BusinessDates.Until(endDate, DateTime.Now);
            var scope = await _branches.CurrentAsync();
            var subs = _branches.FilterByClient(_context.Subscriptions.AsNoTracking(), scope, s => s.ClientId);

            var newSubscriptions = await subs
                .Where(s => s.StartDate >= start && s.StartDate <= end)
                .CountAsync();

            var expiredSubscriptions = await subs
                .Where(s => s.EndDate >= start && s.EndDate <= end && !s.IsActive)
                .CountAsync();

            var activeSubscriptions = await subs
                .Where(s => s.IsActive && s.EndDate > DateTime.Now)
                .CountAsync();

            var byPlan = await subs
                .Where(s => s.StartDate >= start && s.StartDate <= end)
                .GroupBy(s => s.Plan.Name)
                .Select(g => new
                {
                    Plan = g.Key,
                    Count = g.Count(),
                    Revenue = g.Sum(s => s.PaidAmount)
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                Period = new { Start = start, End = end },
                Summary = new
                {
                    NewSubscriptions = newSubscriptions,
                    ExpiredSubscriptions = expiredSubscriptions,
                    ActiveSubscriptions = activeSubscriptions,
                    RenewalRate = (newSubscriptions + expiredSubscriptions) > 0
                        ? (double)newSubscriptions / (newSubscriptions + expiredSubscriptions) * 100
                        : 0
                },
                ByPlan = byPlan
            }));
        }

        // 👥 تقرير العملاء ونسب النشاط اللحظية
        [HttpGet("clients")]
        public async Task<IActionResult> GetClientsReport()
        {
            var scope = await _branches.CurrentAsync();
            // التقرير يُسلَّم للمركز ويُوقَّع عليه: عددُ عملاءِ شركةٍ أخرى في كشفِ مركزه
            // يُقرأ أداءً لم يحققه.
            var clients = _branches.Filter(_context.Clients.AsNoTracking(), scope, c => c.BranchId);

            var totalClients = await clients.CountAsync();

            var activeClients = await _branches
                .FilterByClient(_context.Subscriptions.AsNoTracking(), scope, s => s.ClientId)
                .Where(s => s.IsActive && s.EndDate > DateTime.Now)
                .Select(s => s.ClientId)
                .Distinct()
                .CountAsync();

            // ⚡ تحسين كفاءة الاستعلام عبر النطاقات بدلاً من دالات Month/Year التي تكسر الـ Indexing
            var firstDayOfMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
            var firstDayOfNextMonth = firstDayOfMonth.AddMonths(1);

            var newClientsThisMonth = await clients
                .CountAsync(c => c.CreatedAt >= firstDayOfMonth && c.CreatedAt < firstDayOfNextMonth);

            var clientsByStatus = await clients
                .GroupBy(c => c.Status)
                .Select(g => new
                {
                    Status = g.Key == "Active" ? "نشط" : "غير نشط",
                    Count = g.Count()
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                TotalClients = totalClients,
                ActiveClients = activeClients,
                InactiveClients = totalClients - activeClients,
                NewClientsThisMonth = newClientsThisMonth,
                ByStatus = clientsByStatus
            }));
        }

        // 👥 تقرير توزيع الموظفين والأدوار داخل الـ ISP
        // م٨ من #422: كانَ نصَّ «Admin» تحتَ حاجزِ الصنفِ «reports.view» — يعدُّ
        // الأسماءَ والأدوارَ، وهو أوسعُ من رؤيةِ اللوائحِ، فرمزُهُ لا قالبَ لهُ.
        // ومن يُمنَحْهُ يُمنَحْ معَ قراءةِ التقاريرِ لا بدلَها: حاجزُ الصنفِ باقٍ.
        [HttpGet("employees")]
        [HasPermission("reports.employees.view")]
        public async Task<IActionResult> GetEmployeesReport()
        {
            var totalEmployees = await _context.Users.CountAsync();

            var employeesByRole = await _context.Users
                .GroupBy(u => u.Role)
                .Select(g => new
                {
                    Role = g.Key,
                    Count = g.Count(),
                    ActiveCount = g.Count(u => u.Status == "Active")
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                TotalEmployees = totalEmployees,
                ByRole = employeesByRole
            }));
        }

        // 📦 تقرير المبيعات وحالة مخزون المعدات (مثل الراوترات والكابلات)
        [HttpGet("products")]
        public async Task<IActionResult> GetProductsReport([FromQuery] DateTime? startDate, [FromQuery] DateTime? endDate)
        {
            var start = BusinessDates.From(startDate, DateTime.Now.AddMonths(-1));
            var end = BusinessDates.Until(endDate, DateTime.Now);

            // 🛠️ إصلاح ثغرة الـ GroupBy: التجميع بناءً على الـ ID والاسم معاً لتفادي دالة First() المكسورة بـ EF Core
            // البيعُ يخرج من رفّ، فالنطاق على الرفّ: حركةٌ في رفّ الجار ليست في تقريره.
            var visibleShelves = await _branches.VisibleWarehouseIdsAsync(await _branches.CurrentAsync());
            var salesQuery = _context.Sales.AsNoTracking()
                .Where(s => s.Date >= start && s.Date <= end);
            if (visibleShelves != null)
                salesQuery = salesQuery.Where(s => s.WarehouseId == null || visibleShelves.Contains(s.WarehouseId.Value));

            var topProductsRaw = await salesQuery
                .GroupBy(s => new { s.ProductId, s.Product.Name })
                .Select(g => new
                {
                    ProductId = g.Key.ProductId,
                    ProductName = g.Key.Name,
                    QuantitySold = g.Sum(s => s.Quantity)
                })
                .OrderByDescending(x => x.QuantitySold)
                .Take(10)
                .ToListAsync();

            // الإيرادُ رقمٌ بعملةِ سطرِ البيعِ لا رقمٌ مجرَّدٌ: جمعُ «Totalِ» دولاريٍّ مع
            // Totalِ ليرِيٍّ في خانةٍ واحدةٍ يُخرجُ عدداً لا يساوي نقوداً ولا بضاعةً،
            // والعملةُ تُقرأُ من السطرِ لا من جهازِ المُشاهِد — فتُجمَعُ لكلِّ عملةٍ على حدةٍ
            // وتُسمَّى، ولا يُخَمَّنُ لها سعرُ تحويلٍ لم يرضَ به أحدٌ.
            var topIds = topProductsRaw.Select(p => p.ProductId).ToList();
            var revenueByCurrency = await salesQuery
                .Where(s => topIds.Contains(s.ProductId))
                .GroupBy(s => new { s.ProductId, s.Currency })
                .Select(g => new
                {
                    g.Key.ProductId,
                    Currency = g.Key.Currency == null || g.Key.Currency == "" ? InvoiceCurrency.Base : g.Key.Currency,
                    Total = g.Sum(s => s.Total)
                })
                .ToListAsync();

            var topProducts = topProductsRaw
                .Select(p => new
                {
                    p.ProductId,
                    p.ProductName,
                    p.QuantitySold,
                    RevenueByCurrency = revenueByCurrency
                        .Where(r => r.ProductId == p.ProductId)
                        .OrderBy(r => r.Currency)
                        .Select(r => new { currency = r.Currency, total = r.Total })
                        .ToList()
                })
                .ToList();

            // الكميةُ رقمٌ على رفٍّ لا على بطاقة: المُقيَّدُ يرى نقصَ رفوفِه وقيمتَها
            // فقط، والمالكُ يرى بطاقةَ الشركة كما اعتاد (الرفوفُ عنده كلُّها).
            var lowStockProducts = visibleShelves == null
                ? await _context.Products.AsNoTracking()
                    .Where(p => p.Quantity <= 10)
                    .Select(p => new
                    {
                        Id = p.Id,
                        Name = p.Name,
                        Quantity = p.Quantity,
                        SellPrice = p.SellPrice,
                        PriceCurrency = p.PriceCurrency == null || p.PriceCurrency == "" ? InvoiceCurrency.Base : p.PriceCurrency
                    })
                    .ToListAsync()
                : await _context.ProductStocks.AsNoTracking()
                    .Where(st => visibleShelves.Contains(st.WarehouseId))
                    .GroupBy(st => new { Id = st.ProductId, Name = st.Product.Name, SellPrice = st.Product.SellPrice, st.Product.PriceCurrency })
                    .Select(g => new
                    {
                        Id = g.Key.Id,
                        Name = g.Key.Name,
                        Quantity = g.Sum(x => x.Quantity),
                        SellPrice = g.Key.SellPrice,
                        PriceCurrency = g.Key.PriceCurrency == null || g.Key.PriceCurrency == "" ? InvoiceCurrency.Base : g.Key.PriceCurrency
                    })
                    .Where(x => x.Quantity <= 10)
                    .ToListAsync();

            // قيمةُ المخزونِ تُجمَعُ داخلَ كلِّ عملةِ رفٍّ لا عبرَها: مضربُ الكميةِ في
            // CostPrice يساوي ما تَساويهُ بطاقةُ المادة، وخلطُ دولارٍ بليرةٍ فيهِ
            // يُقيّمُ الرفَّ بأرقامٍ لا بسعرٍ واحد.
            var stockValueRaw = visibleShelves == null
                ? await _context.Products.AsNoTracking()
                    .GroupBy(p => p.PriceCurrency)
                    .Select(g => new { Currency = g.Key, Value = g.Sum(p => (decimal?)p.Quantity * p.CostPrice) })
                    .ToListAsync()
                : await _context.ProductStocks.AsNoTracking()
                    .Where(st => visibleShelves.Contains(st.WarehouseId))
                    .GroupBy(st => st.Product.PriceCurrency)
                    .Select(g => new { Currency = g.Key, Value = g.Sum(st => (decimal?)st.Quantity * st.Product.CostPrice) })
                    .ToListAsync();

            var stockValueByCurrency = stockValueRaw
                .Select(x => new
                {
                    Currency = string.IsNullOrEmpty(x.Currency) ? InvoiceCurrency.Base : x.Currency,
                    Value = x.Value ?? 0m
                })
                .GroupBy(x => x.Currency)
                .Select(g => new { currency = g.Key, total = g.Sum(x => x.Value) })
                .OrderBy(x => x.currency)
                .ToList();

            return Ok(ApiResponse<object>.Ok(new
            {
                Period = new { Start = start, End = end },
                TopProducts = topProducts,
                LowStockProducts = lowStockProducts,
                StockValueByCurrency = stockValueByCurrency
            }));
        }

        // 💵 تصدير التقرير المالي إلى Excel / CSV مع دعم كامل ومضمون للغة العربية
        [HttpGet("export/financial")]
        public async Task<IActionResult> ExportFinancialReport([FromQuery] DateTime? startDate, [FromQuery] DateTime? endDate)
        {
            var start = BusinessDates.From(startDate, DateTime.Now.AddMonths(-1));
            var end = BusinessDates.Until(endDate, DateTime.Now);

            // الملف يخرج من اليد إلى خارج النظام، فما ليس في نطاق صاحبه لا يجوز أن يكون
            // في دفتره المحمَّل.
            var payments = await _branches
                .FilterByClient(_context.Payments.AsNoTracking()
                    .Where(p => p.Date >= start && p.Date <= end && p.Status == "Completed"),
                    await _branches.CurrentAsync(), p => p.ClientId)
                .Include(p => p.Client)
                .OrderBy(p => p.Date)
                .ToListAsync();

            var csvBuilder = new StringBuilder();
            csvBuilder.AppendLine("التاريخ,اسم العميل,المبلغ,طريقة الدفع,الرقم المرجعي");

            // الحقل النصي الذي يبدأ بـ = أو + أو - أو @ أو Tab ينفذه Excel عند فتح الملف:
            // اسم عميل أو رقم مرجعي يحوي «=HYPERLINK(...)» يصل إلى دفتر المحاسب.
            // الأرقام والتواريخ تُترك بلا اقتباس كما هي لتبقى قابلة للجمع في Excel.
            static string Cell(string value)
            {
                var text = value ?? string.Empty;
                if (text.Length > 0 && (text[0] == '=' || text[0] == '+' || text[0] == '-'
                        || text[0] == '@' || text[0] == '\t' || text[0] == '\r'))
                    text = "'" + text;
                return '"' + text.Replace("\"", "\"\"") + '"';
            }

            // التاريخ والمبلغ لا يُتركان للثقافة الحالية: خادمٌ بثقافة عربية (ar-SA مثلاً)
            // يُبدّل التقويم إلى الهجري والأرقام إلى شكلها الأصلي، فتخرج الأعمدة مكسورة
            // أو بتواريخ لا يطابقها المحاسب. المبلغ منزلتان ثابتان بلا فاصلة آلاف.
            foreach (var p in payments)
            {
                var name = p.Client?.FullName ?? "عميل غير معروف";
                csvBuilder.AppendLine(string.Join(',',
                    p.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Cell(name),
                    p.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                    Cell(p.PaymentMethod),
                    Cell(p.ReferenceNumber)));
            }

            // 💡 حقن الـ UTF-8 BOM (0xEF, 0xBB, 0xBF) ليتعرف Excel على الحروف العربية مباشرة دون تشويه
            var csvBytes = Encoding.UTF8.GetBytes(csvBuilder.ToString());
            var bom = new byte[] { 0xEF, 0xBB, 0xBF };
            var finalFileBytes = bom.Concat(csvBytes).ToArray();

            var from = start.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var to = end.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            return File(finalFileBytes, "text/csv; charset=utf-8", $"financial_report_{from}_{to}.csv");
        }
    }
}