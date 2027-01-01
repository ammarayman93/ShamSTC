using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Security.Claims;

namespace ISPSystem.backend.Controllers
{
    [ApiController]
    [Route("api/invoices")]
    [Authorize]
    public class InvoicesController : ControllerBase
    {
        private readonly InvoiceService _invoiceService;
        private readonly PdfService _pdfService;
        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;
        private readonly SystemSettingService _settings;
        private readonly MessagingService _messaging;

        public InvoicesController(InvoiceService invoiceService, PdfService pdfService,
            AppDbContext context, BranchScopeService branches, SystemSettingService settings,
            MessagingService messaging)
        {
            _invoiceService = invoiceService;
            _pdfService = pdfService;
            _context = context;
            _branches = branches;
            _settings = settings;
            _messaging = messaging;
        }

        private int? UserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        // NameIdentifier يحمل Id العميل فقط عندما يكون التوكن صادراً لبوابة العميل
        // (JwtService.GenerateToken(client) يضع Type=client). توكن الموظف يحمل Id مستخدم
        // من جدول Users، ومطابقته مع ClientId كانت تُظهر فواتير عميل آخر.
        private int? ClientAccountId
        {
            get
            {
                var type = User.FindFirstValue("Type");
                if (!string.Equals(type, "client", StringComparison.OrdinalIgnoreCase))
                    return null;
                return UserId;
            }
        }

        [HttpGet("{id}")]
        [Authorize(Roles = "Admin,Accountant,Support,Employee,Client")]
        public async Task<IActionResult> GetInvoiceById(int id)
        {
            // بابانِ لا بابٌ واحد: توكنُ العميلِ لا يقفُ في صفِّ الموظفين، فمسارُهُ
            // ملكيّتُهُ وحدها، ومسارُ الموظفِ يُحاسَبُ على المركزِ ثم على الفاعل.
            var ownClientId = ClientAccountId;
            var invoice = ownClientId.HasValue
                ? await _invoiceService.GetOwnedById(id, ownClientId.Value)
                : await _invoiceService.GetById(id);

            if (invoice == null)
                return NotFound(ApiResponse<string>.Fail("الفاتورة المطلوبة غير موجودة"));

            // تفاصيل الصندوق عبر الدفعات
            var payments = await _context.Payments
                .Include(p => p.CashBox)
                .Where(p => p.InvoiceId == id)
                .Select(p => new
                {
                    p.Id,
                    p.Amount,
                    p.Date,
                    p.CashBoxId,
                    CashBoxName = p.CashBox != null ? p.CashBox.Name : null,
                    CashBoxCode = p.CashBox != null ? p.CashBox.Code : null
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                invoice,
                payments,
                defaultCashBox = "صندوق التفعيلات (ACT)"
            }));
        }

        [HttpGet("{id}/pdf")]
        [Authorize(Roles = "Admin,Accountant,Support,Employee,Client")]
        public async Task<IActionResult> GetInvoicePdf(int id)
        {
            // pdf يحمل اسم العميل وهاتفه وعنوانه ومبلغ الفاتورة — لصاحبها ولموظفين فقط.
            // وصاحبُها يُطلَبُ من الاستعلامِ لا من الحارس: بوابةُ العميلِ لا تُسألُ محاورُ
            // الموظفين، وسطرُ جارِها لا يُرجَعُ به أصلاً.
            var ownPdfClientId = ClientAccountId;
            if (ownPdfClientId.HasValue)
            {
                var owned = await _invoiceService.GetOwnedById(id, ownPdfClientId.Value);
                if (owned == null)
                    return NotFound(ApiResponse<string>.Fail("الفاتورة المطلوبة غير موجودة"));
                return await RenderInvoicePdfAsync(owned);
            }

            var invoice = await _context.Invoices
                .Include(i => i.Client)
                .Include(i => i.Subscription)
                    .ThenInclude(s => s.Plan)
                .FirstOrDefaultAsync(i => i.Id == id);

            if (invoice == null)
                return NotFound(ApiResponse<string>.Fail("الفاتورة المطلوبة غير موجودة"));

            // وموظّف المركز لا يُصدّر pdf جاره: الحارس على القراءة وحدها كان يترك
            // المستخرج الورقي بكل بياناته خارج النطاق.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), invoice.ClientId, "الفاتورة");
            // والفاعلُ كالمركزِ في المستخرجِ الورقي: اسمُ العميلِ وهاتفُه ومبلغُه في
            // صفحةٍ واحدةٍ، فمَن لا يراهُ في قائمتِهِ لا يُطلَعُ عليهُ من شريطِ العنوان.
            await _invoiceService.EnsureVisibleAsync(invoice);

            return await RenderInvoicePdfAsync(invoice);
        }

        private async Task<IActionResult> RenderInvoicePdfAsync(Invoice invoice)
        {
            // الاشتراكُ اختياريٌّ في الفاتورة لا في العميل: رسومُ تركيبٍ أو بندٌ يدويٌّ مستندٌ
            // رسميٌّ كاملٌ بنفسه، فكان شرطُ الباقةِ يرمي 400 في وجهِ الموظفِ على ثلثِ الفواتير.
            if (invoice.Client == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات الفاتورة أو العميل المرتبط بها غير مكتملة في النظام"));

            var brand = await _settings.GetBrandAsync();
            var pdf = _pdfService.GenerateInvoicePdf(invoice, invoice.Client, invoice.Subscription,
                invoice.Subscription?.Plan, brand);
            return File(pdf, "application/pdf", $"Invoice_{invoice.InvoiceNumber}.pdf");
        }

        /// <summary>
        /// قائمة فواتير الاشتراك مع ربط صندوق التفعيلات — صفحة واحدة + خلاصتها.
        /// الشكل كبقية القوائم المرقّمة في النظام: {total, page, pageSize, summary, data}
        /// الخلاصة على ما يراه الطالب لا على الدفتر كلّه: موظّف المركز يرى مالَ مركزه.
        /// </summary>
        // قائمةُ أدوارٍ هنا تُبطِلُ منحَ «فواتير الاشتراك» من شاشةِ الموظفين: المنحُ
        // الفرديُّ لا يغيّرُ الدور، فصاحبُها يُطرَدُ من قائمةٍ تُعرَضُ لهُ.
        [HttpGet]
        [HasPermission("invoices.view")]
        public async Task<IActionResult> GetAll([FromQuery] int page = 1,
            [FromQuery] int pageSize = InvoiceService.DefaultPageSize,
            [FromQuery] int? branchId = null)
        {
            var result = await _invoiceService.GetPagedDetailed(page, pageSize, branchId);
            return Ok(ApiResponse<object>.Ok(new
            {
                total = result.Total,
                page = result.Page,
                pageSize = result.PageSize,
                summary = new
                {
                    count = result.Total,
                    paidAmount = result.PaidAmount,
                    unpaidAmount = result.UnpaidAmount,
                    overdueCount = result.OverdueCount
                },
                data = result.Rows
            }));
        }

        [HttpPost]
        [HasPermission("invoices.create")]
        public async Task<IActionResult> Create([FromBody] CreateInvoiceDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات الفاتورة غير صالحة"));

            var invoice = await _invoiceService.Create(dto);

            // فاتورةٌ صدرت يدوياً من الموظّف — الإشعارُ لا يُسقط الفاتورةَ: الدالّةُ
            // تحرس نفسها وتكتب فشلَها في السجلّ، فيبقى الماليُّ صحيحاً والرسالةُ قابلةً للإعادة.
            await _messaging.EnqueueInvoiceAsync(invoice.Id, UserId);

            return Ok(ApiResponse<Invoice>.Ok(invoice));
        }

        /// <summary>
        /// سداد فاتورة اشتراك → الصندوق المختار (التفعيلات ما لم يُطلب غيره أو تُطلب عملة)
        /// </summary>
        [HttpPut("{id}/pay")]
        [HasPermission("invoices.pay")]
        public async Task<IActionResult> MarkAsPaid(int id, [FromBody] MarkInvoicePaidDto dto = null)
        {
            try
            {
                var result = await _invoiceService.MarkAsPaid(
                    id, UserId, dto?.CashBoxId, dto?.SettlementCurrency, dto?.SettlementRate,
                    // إذ كانَ «true» بلا سؤالٍ: كلُّ يدٍ تمرُّ من «invoices.pay» تملكُ
                    // جيبَ زميلِها. الوكالةُ الآنَ رمزٌ تسمّيهِ شاشةُ الأدوارِ، والصندوقُ
                    // بلا حاملٍ يمشي كما كانَ — فالمشموعُ به جيبُ الشركةِ لا اسمُ كاتبِهِ.
                    actorIsSupervisor: await HttpContext.MayOverrideCustodyAsync(UserId));
                return Ok(ApiResponse<object>.Ok(result));
            }
            // رفض النطاق 403 لا خطأ إدخال 400: «الفاتورة لمركزٍ آخر» قرارُ صلاحية،
            // والواجهة تختلف في عرضه (رسالةٌ باردة مقابل حقلٍ أحمر).
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("client")]
        public async Task<IActionResult> GetClientInvoices()
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue)
                return Forbid();

            var invoices = await _context.Invoices
                .Where(i => i.ClientId == clientId.Value)
                .OrderByDescending(i => i.Date)
                .ToListAsync();

            return Ok(ApiResponse<List<Invoice>>.Ok(invoices));
        }
    }
}
